using FFXIVClientStructs.FFXIV.Client.Graphics.Environment;
using FFXIVClientStructs.FFXIV.Client.System.Resource.Handle;

namespace InstantPose.Game;

/// <summary>
/// The game calls behind <see cref="StageSky"/>, as Bridge spike 4 of 2026-12-14 made them (the vault's Duty Scene Rebuild, "Live spike 4"):
/// <list type="bullet">
/// <item>The file is ClientStructs' <c>ResourceHandle.GetAsync(path)</c>, which works out the category, type and hash from the path and ends in
/// the resource manager's async get, the call the spike's load ended in (it was loaded at once). It is ready once the handle's +0xA8 reads 2,
/// its load state reads 7 and its environment set instance (+0xC0) is there, and given back with <c>DecRef</c> on the handle only (the instance's own reference calls,
/// vf2 and vf3, are never made).</item>
/// <item>A weather's section is the game's lookup <c>(instance+0x10, weather)</c>: the instance holds the weathers' byte ids at +0x10, the
/// sections (0x3C8 bytes each) at +0x18 and their count in the low 16 bits of +0x20. What it returns is used only when it lies on a section of
/// that array: a twin function (0x86640) has the same prologue and another stride.</item>
/// <item>A section is evaluated by the game's <c>(section, EnvManager.DayTimeSeconds, null)</c> into its state at +0xD0, laid out as the
/// environment state; its 0x2F0 bytes after the virtual table are copied over the destination's, as the game's own state copy (0x69910) does.</item>
/// </list>
/// The two functions are found by signature, scanned once on a worker thread (<see cref="Prepare"/>, or the Bridge's first stage call), each used
/// only when it matches exactly once, never hooked. The sky is written by the state copy detour, so without that hook it is unavailable too.
/// Framework thread only, but for the scans.
/// </summary>
/// <param name="copyHookProblem">Why the state copy hook can't be made, or null.</param>
internal sealed unsafe class StageEnvGame(HookFactory hooks, Func<string?> copyHookProblem) : IStageEnv
{
    // Offline (game 2026.11.25.0000.0000, scanned 2026-12-14): each unique. The lookup's prologue matches twice up to its first return (its
    // twin 0x86640), so it is reached through its call in the environment part function (0x6ED59), followed.
    private const string SectionSignature = "E8 ?? ?? ?? ?? 48 8B F0 48 85 C0 74 15 4C 8B C7";
    private const string EvaluateSignature = "48 89 5C 24 18 55 57 41 56 48 8B EC 48 83 EC 60 0F 29 7C 24 50 49 8B F8 44 0F 29 4C 24 30 0F 28 F9 F3 44 0F 10 49 08 48 8B D9";

    /// <summary>The offline offsets the signatures reach; report only.</summary>
    public const long OfflineSection = 0x866B0, OfflineEvaluate = 0x6D280;

    // The handle's read and load states once loaded (the load state as a model's, WorldStage.ModelLoaded), its instance, the instance's weather ids, sections and count, a section's size and its state.
    private const byte HandleRead = 2, HandleLoaded = WorldStage.ModelLoaded;
    private const int InstanceOffset = 0xC0, IdsOffset = 0x10, SectionsOffset = 0x18, CountOffset = 0x20, SectionSize = 0x3C8;
    private const int StateOffset = 0xD0, StateBytes = 0x2F0;
    // A guard on the section count, far past any file's.
    private const int MaxSections = 256;

    private readonly Lazy<SignatureScan> sectionScan = new(() => hooks.Scan(SectionSignature));
    private readonly Lazy<SignatureScan> evaluateScan = new(() => hooks.Scan(EvaluateSignature));
    private Task? scanning;

    // The handles this game loaded and hasn't given back.
    private readonly HashSet<nint> handles = [];

    /// <summary>The two scans with the offline offsets they should reach; the first call scans (on whatever thread asks) or waits for the running ones.</summary>
    public IReadOnlyList<WorldScan> Scans =>
    [
        new("Environment section lookup", "offline 2026-12-14, its call followed", [(nint)OfflineSection], sectionScan.Value),
        new("Environment section evaluate", "offline 2026-12-14", [(nint)OfflineEvaluate], evaluateScan.Value),
    ];

    public void Prepare() => scanning ??= Task.Run(() =>
    {
        _ = sectionScan.Value;
        _ = evaluateScan.Value;
    });

    private bool Scanned => sectionScan.IsValueCreated && evaluateScan.IsValueCreated;

    public bool Ready => Scanned && Usable(sectionScan.Value) && Usable(evaluateScan.Value);

    public string? Problem => copyHookProblem() is { } copy ? $"The environment state copy hook isn't available: {copy}."
        : Scanned && !Ready ? $"A duty sky function wasn't found once: {string.Join(", ", Scans.Where(scan => !Usable(scan.Scan)).Select(scan => scan.Name))}."
        : null;

    private static bool Usable(SignatureScan scan) => scan.Matches == 1 && scan.Offset != null;

    private nint Function(Lazy<SignatureScan> scan) =>
        Ready ? hooks.ModuleBase + scan.Value.Offset!.Value : throw new InvalidOperationException("the duty sky's functions aren't ready");

    public nint Load(string path)
    {
        var handle = ResourceHandle.GetAsync(path, 0, 0, 0);
        if (handle == null)
            return 0;
        handles.Add((nint)handle);
        return (nint)handle;
    }

    public bool Loaded(nint handle) =>
        handles.Contains(handle) && ((ResourceHandle*)handle)->ReadState == HandleRead && ((ResourceHandle*)handle)->LoadState == HandleLoaded
        && Instance(handle) != 0;

    /// <summary>The handle's read and load states and reference count, while this game holds it (the Bridge's report).</summary>
    public (byte ReadState, byte LoadState, uint RefCount)? HandleState(nint handle)
    {
        if (!handles.Contains(handle))
            return null;
        var resource = (ResourceHandle*)handle;
        return (resource->ReadState, resource->LoadState, resource->RefCount);
    }

    public byte[] Weathers(nint handle)
    {
        if (!Loaded(handle))
            return [];
        var instance = Instance(handle);
        var ids = *(byte**)(instance + IdsOffset);
        var count = *(ushort*)(instance + CountOffset);
        return ids == null || count is 0 or > MaxSections ? [] : new ReadOnlySpan<byte>(ids, count).ToArray();
    }

    public nint Section(nint handle, byte weather)
    {
        if (!Loaded(handle))
            return 0;
        var instance = Instance(handle);
        var sections = *(nint*)(instance + SectionsOffset);
        var count = *(ushort*)(instance + CountOffset);
        if (sections == 0 || count is 0 or > MaxSections)
            return 0;
        var section = ((delegate* unmanaged<nint, byte, nint>)Function(sectionScan))(instance + IdsOffset, weather);
        var offset = (long)section - sections;
        return section != 0 && offset >= 0 && offset < (long)count * SectionSize && offset % SectionSize == 0 ? section : 0;
    }

    public void Apply(nint section, nint dest)
    {
        var env = EnvManager.Instance();
        if (env == null)
            throw new InvalidOperationException("there is no environment manager");
        ((delegate* unmanaged<nint, float, nint, void>)Function(evaluateScan))(section, env->DayTimeSeconds, 0);
        Buffer.MemoryCopy((byte*)section + StateOffset + 8, (byte*)dest + 8, StateBytes, StateBytes);
    }

    public void Release(nint handle)
    {
        if (handles.Remove(handle))
            ((ResourceHandle*)handle)->DecRef();
    }

    private static nint Instance(nint handle) => *(nint*)(handle + InstanceOffset);
}
