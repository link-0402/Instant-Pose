using Dalamud.Hooking;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Graphics.Environment;
using CsFramework = FFXIVClientStructs.FFXIV.Client.System.Framework.Framework;

namespace InstantPose.Game;

/// <summary>
/// A world signature scanned only for the report: whose it is, where in their code, and the functions the offline disassembly of 2026-12-04
/// found it at (two for Brio's time signature).
/// </summary>
internal sealed record WorldScan(string Name, string Source, nint[] Expected, SignatureScan Scan);

/// <summary>
/// The world hooks, each made through <see cref="HookFactory.FromScan"/> (one function only) and left off until the <see cref="WorldPlan"/>
/// needs it (<see cref="Apply"/>), the vault's rule that Brio's and Ktisis's always-on environment hooks break (p6-map section 7):
/// <list type="bullet">
/// <item>The environment state copy, by Ktisis's call signature (<c>Scene/Modules/EnvModule.cs</c>, GPL-3.0; Brio's prologue reaches the same
/// function). It has two callers (p6-map section 7, fact 1), and neither plugin's detour checks where it copies to, so both override both
/// copies. Here, after the game's copy, only a copy into <c>&amp;EnvManager.Instance()-&gt;EnvState</c> on the framework thread is ours
/// (<see cref="EnvSections.Frame"/>): the stage's duty sky is written first while the plan holds it, then the game's fresh values of the
/// overridden sections go to the baseline and the plan's are written. Calls into any other destination are counted with the last one seen, for
/// open check 1.</item>
/// <item>The environment manager update, by Ktisis's signature: before the game's update, the held weather goes into <c>ActiveWeather</c>
/// (Ktisis's <c>EnvUpdateDetour</c>, here only for <c>EnvManager.Instance()</c> on the framework thread and without its time write), or, on
/// the individual weather route (<see cref="WorldLocks.Route"/>), to the weather manager as its individual weather.</item>
/// <item>The water update, by Ktisis's signature (Brio's reaches the same function): skipped, returning 0, while the water is frozen, as both
/// do.</item>
/// <item>The Eorzea time update (0xE15700), by Ktisis's signature: made and never turned on while <see cref="WorldLocks.TimeByHook"/> is off,
/// the fallback of p6-map open check 2. On, before the game's function it would write the held time into <c>EorzeaTimeOverride</c> with
/// <c>IsEorzeaTimeOverridden</c> set (Ktisis's <c>UpdateTimeDetour</c> writes the clock and the override without the flag, which the game
/// adds to the clock as an offset). Not part of the probe.</item>
/// </list>
/// Ktisis's housing SSAO signature (<c>Services/Data/HousingDataService.cs</c>) is scanned at load and never hooked: its one function is
/// called by <c>WorldState.WriteSsao</c> (<see cref="SsaoAddress"/>). Brio's state copy, territory weather, Eorzea time, water and
/// "environment part" signatures are scanned only, never hooked, for the Bridge's report; those scans run on the first report and are kept.
/// </summary>
internal sealed unsafe class WorldHooks : IDisposable
{
    // Ktisis EnvModule.cs:104. Offline: one call site, +0x74707, reaching +0x69910 (Brio's prologue's function).
    private const string CopySignature = "E8 ?? ?? ?? ?? 49 3B F5 75 0D";

    // Ktisis EnvModule.cs:119. Offline: unique, +0x74250, a short wrapper with one caller.
    private const string UpdateSignature = "40 53 48 83 EC 30 48 8B 05 ?? ?? ?? ?? 48 8B D9 0F 29 74 24 ??";

    // Ktisis EnvModule.cs:141. Offline: unique, +0x299120, one caller.
    private const string WaterSignature = "48 8B C4 48 89 58 18 57 48 81 EC ?? ?? ?? ?? 0F B6 B9 ?? ?? ?? ??";

    // Ktisis EnvModule.cs:129. Offline: unique, +0xE15700, one caller (+0x604B77, beside the territory weather update's call).
    private const string TimeSignature = "48 89 5C 24 ?? 57 48 83 EC 30 4C 8B 15 ?? ?? ?? ??";

    private const string BrioCopySignature = "0F 10 42 08 0F 11 41 08 F2 0F 10 4A 18";
    // Brio's detour skips the whole function (EnvironmentService.cs:280-284); not adopted.
    private const string BrioTerritoryWeatherSignature = "48 89 5C 24 ?? 55 56 57 48 83 EC ?? 48 8B F9 48 8D 0D";
    // Matches twice offline (+0xD3670, +0xD37B0), two framework functions that also update the frame timing: FromScan would refuse it.
    private const string BrioTimeSignature = "48 89 5C 24 ?? 57 48 83 EC ?? 48 8B F9 48 8B DA 48 81 C1 ?? ?? ?? ?? E8 ?? ?? ?? ?? 4C";
    private const string BrioWaterSignature = "48 8B C4 48 89 58 ?? 57 48 81 EC ?? ?? ?? ?? 0F B6 B9";
    // Brio's own comment says the override inside it crashed the game (EnvironmentService.cs:246-278).
    private const string BrioEnvironmentPartSignature = "48 89 5C 24 10 57 48 83 EC 30 80 B9 ?? ?? ?? ?? ?? 49 8B F8 0F ?? ?? ?? ?? 48 ?? ?? 0F 28";
    // Ktisis HousingDataService.cs:113. Offline: unique, +0xE20E50; called, not hooked.
    private const string SsaoSignature = "48 89 5C 24 ?? 57 48 83 EC ?? 48 8B 79 ?? 0F B6 DA";

    private delegate nint CopyDelegate(nint dest, nint source);
    private delegate nint UpdateDelegate(EnvManager* env, float a2, float a3);
    private delegate nint WaterDelegate(nint renderer);
    private delegate void TimeDelegate(nint a1);

    private readonly HookFactory hooks;
    private readonly WorldBaseline baseline;
    private readonly IPluginLog log;
    private readonly SignatureScan copyScan;
    private readonly SignatureScan updateScan;
    private readonly SignatureScan waterScan;
    private readonly SignatureScan timeScan;
    private readonly SignatureScan ssaoScan;
    private readonly Hook<CopyDelegate>? copyHook;
    private readonly Hook<UpdateDelegate>? updateHook;
    private readonly Hook<WaterDelegate>? waterHook;
    private readonly Hook<TimeDelegate>? timeHook;
    private readonly Lazy<IReadOnlyList<WorldScan>> scans;
    private long copyOurs;
    private long copyOther;
    private long copyWrites;
    private long offThread;
    private long weatherWrites;
    private long waterSkips;
    private long timeWrites;
    private nint lastOther;
    // Swapped whole by Apply; the detours read it once per call.
    private volatile WorldPlan plan = WorldPlan.None;

    /// <param name="baseline">Takes the game's fresh section values from the state copy detour.</param>
    public WorldHooks(HookFactory hooks, WorldBaseline baseline, IPluginLog log)
    {
        this.hooks = hooks;
        this.baseline = baseline;
        this.log = log;
        copyScan = hooks.Scan(CopySignature);
        copyHook = hooks.FromScan<CopyDelegate>(CopyHook, copyScan, CopyDetour);
        updateScan = hooks.Scan(UpdateSignature);
        updateHook = hooks.FromScan<UpdateDelegate>(UpdateHook, updateScan, UpdateDetour);
        waterScan = hooks.Scan(WaterSignature);
        waterHook = hooks.FromScan<WaterDelegate>(WaterHook, waterScan, WaterDetour);
        timeScan = hooks.Scan(TimeSignature);
        timeHook = hooks.FromScan<TimeDelegate>(TimeHook, timeScan, TimeDetour);
        ssaoScan = hooks.Scan(SsaoSignature);
        if (SsaoProblem is { } problem)
            log.Warning(problem);
        scans = new Lazy<IReadOnlyList<WorldScan>>(ScanAll);
    }

    public HookStatus CopyHook { get; } = new("Environment state copy", "Ktisis signature");

    public HookStatus UpdateHook { get; } = new("Environment update", "Ktisis signature");

    public HookStatus WaterHook { get; } = new("Water update", "Ktisis signature");

    public HookStatus TimeHook { get; } = new("Eorzea time update", "Ktisis signature");

    /// <summary>The scans of the four hooked signatures, made at load.</summary>
    public SignatureScan CopyScan => copyScan;

    public SignatureScan UpdateScan => updateScan;

    public SignatureScan WaterScan => waterScan;

    public SignatureScan TimeScan => timeScan;

    /// <summary>The housing SSAO function's scan, made at load.</summary>
    public SignatureScan SsaoScan => ssaoScan;

    /// <summary>The housing SSAO function's address when the signature reaches one function, else 0.</summary>
    public nint SsaoAddress => ssaoScan.Offset is { } offset ? hooks.ModuleBase + offset : 0;

    /// <summary>Why the housing SSAO can't be set (the signature reaches no function or several), or null.</summary>
    public string? SsaoProblem => ssaoScan.Offset != null ? null
        : "Ambient occlusion (SSAO) can't be changed: the game function for it wasn't found.";

    /// <summary>The report-only scans; the first call scans (a pass over the game's code each), on whatever thread asks.</summary>
    public IReadOnlyList<WorldScan> Scans => scans.Value;

    /// <summary>The plan the detours follow now.</summary>
    public WorldPlan Plan => plan;

    /// <summary>The stage's duty sky, written by the state copy detour while the plan holds it (<see cref="WorldPlan.DutySky"/>); set once at start.</summary>
    public StageSky? Sky { get; set; }

    public bool CopyOn => copyHook?.IsEnabled == true;

    public bool UpdateOn => updateHook?.IsEnabled == true;

    public bool WaterOn => waterHook?.IsEnabled == true;

    public bool TimeOn => timeHook?.IsEnabled == true;

    /// <summary>The time detour's writes of the held time (only while the time hook is on).</summary>
    public long TimeWrites => Interlocked.Read(ref timeWrites);

    /// <summary>
    /// The state copy detour's framework-thread calls into the environment manager's state (ours) and into any other destination, the copies
    /// it wrote the plan's sections into, and the last other destination; counted only while the hook is on.
    /// </summary>
    public (long Ours, long Other, long Writes, nint LastOther) CopyCalls =>
        (Interlocked.Read(ref copyOurs), Interlocked.Read(ref copyOther), Interlocked.Read(ref copyWrites), lastOther);

    /// <summary>Calls of the copy and update detours off the framework thread, left to the game; the update detour's weather writes; the water updates skipped.</summary>
    public (long OffThread, long WeatherWrites, long WaterSkips) OtherCalls =>
        (Interlocked.Read(ref offThread), Interlocked.Read(ref weatherWrites), Interlocked.Read(ref waterSkips));

    /// <summary>The address relative to the game module, or 0 for 0.</summary>
    public nint Rva(nint address) => address == 0 ? 0 : address - hooks.ModuleBase;

    /// <summary>Hands the detours <paramref name="next"/> and turns each hook on while it needs it, off otherwise. Framework thread.</summary>
    public void Apply(WorldPlan next)
    {
        plan = next;
        Set(CopyHook, copyHook, next.NeedsCopy);
        Set(UpdateHook, updateHook, next.NeedsUpdate);
        Set(WaterHook, waterHook, next.NeedsWater);
        Set(TimeHook, timeHook, next.NeedsTime);
    }

    private void Set<T>(HookStatus status, Hook<T>? hook, bool on) where T : Delegate
    {
        if (hook == null || hook.IsDisposed || hook.IsEnabled == on)
            return;
        if (on)
            hooks.Enable(status, hook);
        else
            hooks.Disable(status, hook);
    }

    private static bool OnFrameworkThread => HookStatus.FrameworkThreadId != 0 && Environment.CurrentManagedThreadId == HookStatus.FrameworkThreadId;

    private IReadOnlyList<WorldScan> ScanAll() =>
    [
        new("state copy", "Ktisis EnvModule.cs:104 (hooked)", [0x69910], copyScan),
        new("state copy", "Brio EnvironmentService.cs:114", [0x69910], hooks.Scan(BrioCopySignature)),
        new("environment update", "Ktisis EnvModule.cs:119 (hooked)", [0x74250], updateScan),
        new("territory weather", "Brio EnvironmentService.cs:111", [0xE15470], hooks.Scan(BrioTerritoryWeatherSignature)),
        new("Eorzea time", "Brio TimeService.cs:97", [0xD3670, 0xD37B0], hooks.Scan(BrioTimeSignature)),
        new("Eorzea time", "Ktisis EnvModule.cs:129 (hooked, off: open check 2's fallback)", [0xE15700], timeScan),
        new("water", "Ktisis EnvModule.cs:141 (hooked)", [0x299120], waterScan),
        new("water", "Brio WorldRenderingService.cs:42", [0x299120], hooks.Scan(BrioWaterSignature)),
        new("environment part", "Brio EnvironmentService.cs:122", [0x6ED00], hooks.Scan(BrioEnvironmentPartSignature)),
        new("housing SSAO", "Ktisis HousingDataService.cs:113 (called)", [0xE20E50], ssaoScan),
    ];

    private nint CopyDetour(nint dest, nint source)
    {
        var result = copyHook!.OriginalDisposeSafe(dest, source);
        var current = plan;
        try
        {
            CopyHook.Record();
            // The baseline is the framework thread's; on any other thread the game's copy stands.
            if (!OnFrameworkThread)
                Interlocked.Increment(ref offThread);
            else
            {
                var expected = WorldState.EnvStateAddress();
                if (EnvSections.Ours(dest, expected))
                    Interlocked.Increment(ref copyOurs);
                else
                {
                    Interlocked.Increment(ref copyOther);
                    lastOther = dest;
                }
                // The stage's duty sky first, then the plan's sections on top of it.
                if (EnvSections.Frame(dest, expected, current, ref *(EnvLayout*)dest, baseline, Sky).Written != WorldParts.None)
                    Interlocked.Increment(ref copyWrites);
            }
        }
        catch (Exception error)
        {
            CopyHook.Fail(error, log);
        }
        return result;
    }

    private nint UpdateDetour(EnvManager* env, float a2, float a3)
    {
        var current = plan;
        try
        {
            UpdateHook.Record();
            if (!OnFrameworkThread)
                Interlocked.Increment(ref offThread);
            // Before the game's update, only into the one environment manager.
            else if (current.Weather is { } weather && env != null && (nint)env == WorldState.EnvManagerAddress())
            {
                // The one-line route switch of p6-map open check 3.
                if (WorldLocks.Route == WeatherRoute.IndividualWeather) WorldState.HoldIndividualWeather(weather); else env->ActiveWeather = weather;
                Interlocked.Increment(ref weatherWrites);
            }
        }
        catch (Exception error)
        {
            UpdateHook.Fail(error, log);
        }
        return updateHook!.OriginalDisposeSafe(env, a2, a3);
    }

    private nint WaterDetour(nint renderer)
    {
        var current = plan;
        try
        {
            WaterHook.Record();
            // Skipping touches nothing of ours, so it holds on whatever thread the game runs it.
            if (current.WaterFrozen)
            {
                Interlocked.Increment(ref waterSkips);
                return 0;
            }
        }
        catch (Exception error)
        {
            WaterHook.Fail(error, log);
        }
        return waterHook!.OriginalDisposeSafe(renderer);
    }

    private void TimeDetour(nint a1)
    {
        var current = plan;
        try
        {
            TimeHook.Record();
            if (!OnFrameworkThread)
                Interlocked.Increment(ref offThread);
            // Before the game's time function: the held time as the override with its flag, never the clock.
            else if (current.Time is { } time && CsFramework.Instance() is var framework && framework != null)
            {
                framework->ClientTime.EorzeaTimeOverride = time;
                framework->ClientTime.IsEorzeaTimeOverridden = true;
                Interlocked.Increment(ref timeWrites);
            }
        }
        catch (Exception error)
        {
            TimeHook.Fail(error, log);
        }
        timeHook!.OriginalDisposeSafe(a1);
    }

    public void Dispose()
    {
        copyHook?.Dispose();
        updateHook?.Dispose();
        waterHook?.Dispose();
        timeHook?.Dispose();
        CopyHook.MarkDisposed();
        UpdateHook.MarkDisposed();
        WaterHook.MarkDisposed();
        TimeHook.MarkDisposed();
    }
}
