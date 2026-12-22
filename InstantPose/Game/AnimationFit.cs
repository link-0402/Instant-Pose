// The Havok load follows VFXEditor (GPL-3.0) through Instant Edit's AnimationNative.Document. See THIRD-PARTY-NOTICES.md.
using System.Runtime.InteropServices;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using FFXIVClientStructs.FFXIV.Client.Graphics.Scene;
using FFXIVClientStructs.Havok.Animation;
using FFXIVClientStructs.Havok.Animation.Animation;
using FFXIVClientStructs.Havok.Common.Base.Container.Array;
using FFXIVClientStructs.Havok.Common.Base.Types;
using FFXIVClientStructs.Havok.Common.Serialize.Resource;
using FFXIVClientStructs.Havok.Common.Serialize.Util;
using InstantPose.Posing;
using Lumina.Excel.Sheets;

namespace InstantPose.Game;

/// <summary>
/// The Animation window's skeleton check, right before every play: <see cref="AnimationRules.SkeletonTooSmall"/> when a body PAP the timeline
/// loads on the actor, as its Penumbra collection resolves it, has a clip with a track past the actor's body skeleton (the game would sample it
/// outside the pose and crash later), <see cref="AnimationRules.NotDrawn"/> while that skeleton can't be read. Copied from Instant Edit's
/// <c>Services/Animations/AnimationEditService.cs</c> (<c>PlayProblemNow</c>, <c>FitsNow</c>), with <c>AnimationRuntime</c>
/// (<c>PartialSize</c>, <c>RaceCode</c>), <c>AnimationResources.ReadResolvedNow</c>, <c>AnimationSkeleton</c> (<c>FitsSize</c>,
/// <c>PapFitsSize</c>) and <c>AnimationNative.Document</c>; the binding's fingerprint is replaced by checks of only what the fit reads. Each
/// file's verdict is kept per skeleton size until the file changes. Expressions, timelines without a known body PAP, non-human actors, actors
/// without a Penumbra collection and files that can't be read play unchecked, as in Instant Edit. Framework thread only.
/// </summary>
internal sealed unsafe class AnimationFit(IDataManager data, PenumbraCollections collections, IPluginLog log)
{
    // Whether a file fits a body skeleton of so many bones and float slots, until the file changes.
    private readonly Dictionary<(string File, long Length, long Written, int Bones, int Floats), bool> verdicts = [];
    // The body timelines no file was found to check for, each logged once.
    private readonly HashSet<ushort> uncheckedTimelines = [];
    private PapLoadTable? table;
    private bool tableRead;

    /// <summary>Whether the timeline may play on the actor now by <see cref="Check"/>; false too when the check fails.</summary>
    public bool Fits(int objectIndex, Character* character, ushort timeline)
    {
        if (!data.GetExcelSheet<ActionTimeline>().TryGetRow(timeline, out var row))
            return false;
        var key = row.Key.ExtractText();
        try
        {
            return Check(objectIndex, character, new AnimationLibraryItem(AnimationLibraryGroup.Other, timeline, key, key, key, row.LoadType)) == null;
        }
        catch (Exception error)
        {
            log.Warning(error, $"Could not check timeline {timeline} against actor {objectIndex}'s skeleton.");
            return false;
        }
    }

    /// <summary>Why <paramref name="item"/> can't play on the actor now; null when it fits or can't be told.</summary>
    public string? Check(int objectIndex, Character* character, AnimationLibraryItem item)
    {
        if (RaceCode(character) is not { } race)
            return null;
        var size = PartialSize(character, 0);
        var collection = size == null ? null : collections.Current(objectIndex);
        var paths = AnimationRules.BodyPapPaths(item.Key, item.LoadType, race, Table());
        if (paths.IsEmpty && uncheckedTimelines.Add(item.Timeline))
            log.Information($"Timeline {item.Timeline} has no known body file, so it plays without the skeleton check.");
        return AnimationRules.BodyPlayProblem(size != null,
            size is { } body && collection is { } owner && paths.Any(path => FitsNow(owner.Id, objectIndex, path, body.Bones, body.Floats) == false));
    }

    /// <summary>Whether the body skeleton is there to read: a redraw takes it away for a few frames.</summary>
    public static bool BodyDrawn(Character* character) => PartialSize(character, 0) != null;

    /// <summary>
    /// Whether the body is final: its draw object a character base with a skeleton whose partial 0 has its animated skeleton with an
    /// animation attached (<c>AnimationControls</c> not empty). A fresh clone gets its skeleton, a frame of bind pose, then its animation, all
    /// after it settled and its freeze took (measured 2026-12-16): a pose applied before lands off. False on anything that can't be read;
    /// every pointer checked, never throws.
    /// </summary>
    public static bool BodyFinal(Character* character)
    {
        var body = character == null ? null : ActorPose.ResolveSlot(character, SkeletonSlot.Body);
        if (body == null || body->Skeleton == null)
            return false;
        var skeleton = body->Skeleton;
        if (skeleton->PartialSkeletonCount < 1 || skeleton->PartialSkeletons == null)
            return false;
        var animated = skeleton->PartialSkeletons[0].GetHavokAnimatedSkeleton(0);
        return animated != null && animated->AnimationControls.Length > 0;
    }

    /// <summary>A human's model race code, such as c0801, or null for any other.</summary>
    public static string? RaceCode(Character* character)
    {
        var drawObject = character == null ? null : character->GetCharacterBase();
        if (drawObject == null || drawObject->GetModelType() != CharacterBase.ModelType.Human)
            return null;
        return $"c{((Human*)drawObject)->RaceSexId:D4}";
    }

    /// <summary>The bones and float slots of the character's partial skeleton <paramref name="partial"/>; null when it can't be read.</summary>
    public static (int Bones, int Floats)? PartialSize(Character* character, int partial)
    {
        var drawObject = character == null ? null : character->GetCharacterBase();
        if (drawObject == null || drawObject->Skeleton == null)
            return null;
        var skeleton = drawObject->Skeleton;
        if (partial < 0 || partial >= skeleton->PartialSkeletonCount || skeleton->PartialSkeletons == null)
            return null;
        var animated = skeleton->PartialSkeletons[partial].GetHavokAnimatedSkeleton(0);
        if (animated == null || animated->Skeleton == null)
            return null;
        return (animated->Skeleton->Bones.Length, animated->Skeleton->FloatSlots.Length);
    }

    /// <summary>The game's PAP load table, read once; null when it can't be read (then every race loads its own paths).</summary>
    private PapLoadTable? Table()
    {
        if (tableRead)
            return table;
        tableRead = true;
        try
        {
            table = data.GetFile(PapLoadTable.GamePath)?.Data is { } bytes ? new PapLoadTable(bytes) : null;
        }
        catch (Exception e)
        {
            log.Warning(e, "The PAP load table couldn't be read; each race's own animation paths are checked.");
        }
        return table;
    }

    /// <summary>Whether the file the collection loads at <paramref name="gamePath"/> fits the skeleton; null when it can't be read.</summary>
    private bool? FitsNow(Guid collection, int objectIndex, string gamePath, int bones, int floats)
    {
        try
        {
            var resolved = collections.Resolve(collection, objectIndex, gamePath);
            var file = Path.IsPathRooted(resolved) ? new FileInfo(resolved) : null;
            var key = (resolved, file?.Length ?? 0, file?.LastWriteTimeUtc.Ticks ?? 0, bones, floats);
            if (verdicts.TryGetValue(key, out var known))
                return known;
            bool fits;
            try { fits = PapFitsSize(Read(resolved), bones, floats); }
            catch (InvalidDataException) { fits = true; }
            if (verdicts.Count >= 256)
                verdicts.Clear();
            verdicts[key] = fits;
            return fits;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            log.Debug(e, $"Could not check {gamePath} against the skeleton.");
            return null;
        }
    }

    /// <summary>A resolved file's bytes: from disk for a rooted path, within the size limit, else from the game's files.</summary>
    private byte[] Read(string resolved)
    {
        if (Path.IsPathRooted(resolved))
        {
            var info = new FileInfo(resolved);
            if (info.Length > AnimationRules.MaxPapSize)
                throw new InvalidDataException("File exceeds the size limit.");
            return File.ReadAllBytes(resolved);
        }
        if (!AnimationRules.SafeGamePath(resolved))
            throw new InvalidDataException("Invalid game path.");
        return data.GetFile(resolved)?.Data ?? throw new FileNotFoundException("The game has no such file.", resolved);
    }

    /// <summary>
    /// Whether every clip of a PAP's bytes fits a skeleton of <paramref name="bones"/> bones and <paramref name="floats"/> float slots. A
    /// binding that can't be read is skipped.
    /// </summary>
    private static bool PapFitsSize(byte[] pap, int bones, int floats)
    {
        using var document = new HavokDocument(AnimationRules.PapHavok(pap));
        for (var i = 0; i < document.Container->Bindings.Length; i++)
        {
            try
            {
                if (!FitsSize(document.Container->Bindings[i].ptr, bones, floats))
                    return false;
            }
            catch (InvalidDataException) { }
        }
        return true;
    }

    /// <summary>Whether every track of the binding lands on one of the skeleton's bones and float slots, after checking what it reads.</summary>
    private static bool FitsSize(hkaAnimationBinding* binding, int bones, int floats)
    {
        if (binding == null || binding->Animation.ptr == null)
            throw new InvalidDataException("Missing animation binding.");
        var animation = binding->Animation.ptr;
        if (animation->NumberOfTransformTracks is < 0 or > 4096 || animation->NumberOfFloatTracks is < 0 or > 4096)
            throw new InvalidDataException("Invalid animation track counts.");
        ValidateArray(binding->TransformTrackToBoneIndices, 4096, "transform binding indices");
        ValidateArray(binding->FloatTrackToFloatSlotIndices, 4096, "float binding indices");
        return AnimationRules.TracksFit(new ReadOnlySpan<short>(binding->TransformTrackToBoneIndices.Data, binding->TransformTrackToBoneIndices.Length),
                   animation->NumberOfTransformTracks, bones) &&
               AnimationRules.TracksFit(new ReadOnlySpan<short>(binding->FloatTrackToFloatSlotIndices.Data, binding->FloatTrackToFloatSlotIndices.Length),
                   animation->NumberOfFloatTracks, floats);
    }

    private static void ValidateArray<T>(hkArray<T> array, int maximum, string name) where T : unmanaged
    {
        if (array.Length < 0 || array.Length > maximum || array.Length > 0 && array.Data == null)
            throw new InvalidDataException($"Invalid Havok {name} array.");
    }

    /// <summary>
    /// A PAP's Havok data loaded by the game's own Havok (Instant Edit's <c>AnimationNative.Document</c>, after VFXEditor): the input kept
    /// pinned while the resource lives, the animation container found by type, its arrays checked. Disposing releases the resource.
    /// </summary>
    private sealed class HavokDocument : IDisposable
    {
        private hkResource* resource;
        private GCHandle input;

        public HavokDocument(byte[] bytes)
        {
            var registry = hkBuiltinTypeRegistry.Instance();
            if (registry == null)
                throw new InvalidDataException("Havok registry is unavailable.");
            var options = new hkSerializeUtil.LoadOptions
            {
                TypeInfoRegistry = registry->GetTypeInfoRegistry(),
                ClassNameRegistry = registry->GetClassNameRegistry(),
            };
            input = GCHandle.Alloc(bytes, GCHandleType.Pinned);
            try
            {
                resource = hkSerializeUtil.LoadFromBuffer((byte*)input.AddrOfPinnedObject(), bytes.Length, null, &options);
                if (resource == null)
                    throw new InvalidDataException("Havok could not load the animation data.");
                var root = (hkRootLevelContainer*)resource->GetContentsPointer("hkRootLevelContainer", registry->GetTypeInfoRegistry());
                if (root == null)
                    throw new InvalidDataException("Missing Havok root container.");
                Container = (hkaAnimationContainer*)root->findObjectByType("hkaAnimationContainer", null);
                if (Container == null)
                    throw new InvalidDataException("The Havok data has no animation container.");
                ValidateArray(Container->Bindings, 4096, "animation bindings");
                ValidateArray(Container->Animations, 4096, "animations");
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        public hkaAnimationContainer* Container { get; private set; }

        public void Dispose()
        {
            // The resource owns the loaded graph; the container isn't released a second time.
            try
            {
                if (resource != null)
                    resource->RemoveReference();
            }
            finally
            {
                resource = null;
                Container = null;
                if (input.IsAllocated)
                    input.Free();
            }
        }
    }
}
