namespace InstantPose.Game;

/// <summary>The layout instances the void hides: BG parts (buildings, rocks, props) and layout VFX.</summary>
internal enum VoidKind
{
    BgPart,
    Vfx,
}

/// <summary>The terrain's plates the void sinks: the ground tiles and the water surfaces.</summary>
internal enum VoidPlateKind
{
    Terrain,
    Water,
}

/// <summary>
/// A layout instance as read now: its address (written only while it is in the maps just read), kind, key in its type's map
/// (<c>InstanceId &lt;&lt; 32 | SubId</c>; with the kind, what tells an address handed out again to another instance) and <c>IsActive</c>.
/// </summary>
internal readonly record struct VoidInstance(nint Address, VoidKind Kind, ulong Key, bool Active);

/// <summary>A terrain or water plate's culling handle and the plate it culls (the handle's +8), as read now.</summary>
internal readonly record struct VoidPlate(nint Handle, nint Plate, VoidPlateKind Kind);

/// <summary>What a restore or drop did: instances made active again, plates raised, and entries forgotten unwritten.</summary>
internal readonly record struct VoidExit(int Shown, int Raised, int Dropped);

/// <summary>The game's layout and terrain as the void needs it (<c>VoidGame</c>). Framework thread only.</summary>
internal interface IVoidGame
{
    /// <summary>The zone now (<c>GameMain.CurrentTerritoryTypeId</c>), 0 without one.</summary>
    uint Territory { get; }

    /// <summary>Every BG part and layout VFX instance of the active and the global layout, read now; empty without a layout.</summary>
    IReadOnlyList<VoidInstance> ReadInstances();

    /// <summary><c>ILayoutInstance.SetActive</c> on an instance <see cref="ReadInstances"/> just gave.</summary>
    void SetActive(nint address, bool active);

    /// <summary>Every terrain and water plate of the active layout's terrains with its culling handle, read now; empty without one.</summary>
    IReadOnlyList<VoidPlate> ReadPlates();

    /// <summary>Submits the plate's own bounds moved far below the zone through the game's bounds update; false (nothing submitted) when its bounds are odd.</summary>
    bool SinkPlate(VoidPlate plate);

    /// <summary>Submits the plate's own bounds again, as the plate's creation does; false (nothing submitted) when they are odd.</summary>
    bool RaisePlate(VoidPlate plate);

    /// <summary>Starts the plates' game function scans in the background, once; never waits for them.</summary>
    void Prepare();

    /// <summary>Whether the scans have finished and every plate function was found exactly once: until then no plate is read or sunk.</summary>
    bool PlatesReady { get; }

    /// <summary>Why the plates can't be sunk (a game function wasn't found exactly once), or null: also null while the scans still run. Never waits.</summary>
    string? PlateProblem { get; }
}

/// <summary>
/// Void mode: the zone's scenery hidden on the client, leaving the actors, the sky and the fog, and put back exactly (measured live in
/// Empyreum 2026-12-14, the vault's Environment Time Weather and Lights, "Hiding the zone"). GPose only.
/// <list type="bullet">
/// <item>On: every BG part and layout VFX instance that is active, in the active and the global layout, is switched off with its own
/// <c>SetActive(false)</c>, its <c>IsActive</c> before kept by address. Shared groups are never touched (their switch cascades to their children,
/// and switching them back on turns on children that were off), nor lights (the game switches them back on by itself).</item>
/// <item>The ground and water: each plate's culling bounds re-submitted 10 km below the zone through the game's own bounds update, the plate's
/// X and Z kept, its handle kept. Skipped, with <see cref="PlateProblem"/>, when a game function for it wasn't found; the rest still hides.
/// The functions are scanned in the background (<see cref="Prepare"/>, the World editor's first draw, or the first on): until the scans are
/// done the instances hide and the plates wait for a sweep. The plate counts and the terrain's flags are never written.</item>
/// <item>While on, every <see cref="SweepSeconds"/> in GPose: instances the game switched on again or streamed in are switched off and kept
/// the same way, and new plates sunk; what was kept for an instance no longer in the maps is forgotten. Found on while out of GPose (GPose's
/// end missed its restore), the scenery is shown again at once.</item>
/// <item>Off (the checkbox, Reset all, GPose end, the unload): the maps read again, and only instances still there whose <c>IsActive</c> now
/// differs from the one kept are written back; then each plate sunk that is still there gets its own bounds again.</item>
/// <item>A zone change and logout forget it all unwritten (the layout is gone), and so does an off in another zone than the on's.</item>
/// <item>The instances another feature owns (<see cref="Excluded"/>, the stage's spawned groups' children, which land in the global layout)
/// are never switched off or kept: the sweep and the off pass them by, and one the sweep had switched off before it was owned is forgotten
/// unwritten. Before any off, written or forgotten, <see cref="Leaving"/> runs first, so the stage goes before the
/// zone comes back.</item>
/// </list>
/// Not a <see cref="WorldParts"/> part: it holds per-instance state over its own game seam, not values the baseline reads. No game access: the
/// offline tests compile this file. Framework thread only.
/// </summary>
internal sealed class WorldVoid(IVoidGame game, Func<bool> gposing, Action<string>? warn = null)
{
    /// <summary>The instance addresses another feature owns, asked at each sweep and off; null for none.</summary>
    public Func<IReadOnlySet<nint>>? Excluded { get; set; }

    /// <summary>
    /// Runs at the start of every off while on, before anything is written: true when the void is forgotten unwritten (a zone change, logout, an
    /// off in another zone), with the reason.
    /// </summary>
    public Action<bool, string>? Leaving { get; set; }

    /// <summary>Runs at the start of every <see cref="Restore"/> (the checkbox, Reset all), on or not, with the reason.</summary>
    public Action<string>? Restoring { get; set; }

    /// <summary>How many instance addresses <see cref="Excluded"/> holds now.</summary>
    public int ExcludedCount => Excluded?.Invoke().Count ?? 0;

    /// <summary>How often, while on, newly active and streamed-in scenery is hidden.</summary>
    public const double SweepSeconds = 0.5;

    public const string NotGPosing = "Enter GPose to hide the zone.";

    // Each instance switched off: its kind, map key and IsActive before, by address.
    private readonly Dictionary<nint, (VoidKind Kind, ulong Key, bool Active)> found = [];
    // Each plate sunk, by its culling handle.
    private readonly Dictionary<nint, VoidPlate> sunk = [];
    private double sinceSweep;

    public bool On { get; private set; }

    /// <summary>The zone the void was switched on in; 0 while off.</summary>
    public uint Territory { get; private set; }

    /// <summary>The plates' problem once the scans have finished; null while they run or when none.</summary>
    public string? PlateProblem => game.PlateProblem;

    /// <summary>Starts the plates' scans in the background (the World editor's draw), so an on doesn't wait for them.</summary>
    public void Prepare() => game.Prepare();

    /// <summary>The instances of the kind switched off and kept.</summary>
    public int Hidden(VoidKind kind) => found.Values.Count(entry => entry.Kind == kind);

    /// <summary>The plates of the kind sunk.</summary>
    public int Sunk(VoidPlateKind kind) => sunk.Values.Count(plate => plate.Kind == kind);

    /// <summary>The kept <c>IsActive</c> of the instance at the address, or null when it wasn't switched off here.</summary>
    public bool? Found(nint address) => found.TryGetValue(address, out var entry) ? entry.Active : null;

    /// <summary>Hides the zone; null when done or on already, else why not.</summary>
    public string? Enable()
    {
        if (!gposing())
            return NotGPosing;
        if (On)
            return null;
        On = true;
        Territory = game.Territory;
        sinceSweep = 0;
        game.Prepare();
        Sweep();
        return null;
    }

    /// <summary>The session's tick: every <see cref="SweepSeconds"/> while on and in GPose, the scenery that came back is hidden again.</summary>
    public void Tick(double seconds)
    {
        if (!On)
            return;
        // GPose ended without its restore (an exit path that failed before it): the scenery shown again now, not left hidden with no checkbox.
        if (!gposing())
        {
            var late = Restore("GPose ended");
            warn?.Invoke($"The void was still on after GPose ended: showed {late.Shown} instances and raised {late.Raised} plates.");
            return;
        }
        sinceSweep += seconds;
        if (sinceSweep < SweepSeconds)
            return;
        sinceSweep = 0;
        // The zone change's event normally drops it first; another zone's layout is never written.
        if (game.Territory != Territory)
        {
            Drop("the zone changed");
            return;
        }
        Sweep();
    }

    /// <summary>
    /// Switches off each active instance (keeping what it was, unless kept already), forgets what was kept for addresses the maps no longer
    /// list, and sinks each plate not sunk yet once the scans are done.
    /// </summary>
    private void Sweep()
    {
        var instances = game.ReadInstances();
        var listed = new HashSet<nint>(instances.Count);
        var owned = Excluded?.Invoke();
        foreach (var instance in instances)
        {
            listed.Add(instance.Address);
            // Another feature's: never switched off or kept. Kept here before it was owned, it is forgotten unwritten (the owner decides its state).
            if (owned != null && owned.Contains(instance.Address))
            {
                found.Remove(instance.Address);
                continue;
            }
            // An address handed out again to another instance (another kind or key) is that instance: what was kept for the old one goes.
            var known = found.TryGetValue(instance.Address, out var entry) && Same(entry, instance);
            if (!known)
                found.Remove(instance.Address);
            if (!instance.Active)
                continue;
            if (!known)
                found[instance.Address] = (instance.Kind, instance.Key, true);
            game.SetActive(instance.Address, false);
        }
        // Streamed out: nothing to write back to, so the counts don't grow as the zone streams.
        foreach (var gone in found.Keys.Where(address => !listed.Contains(address)).ToList())
            found.Remove(gone);
        if (!game.PlatesReady)
            return;
        foreach (var plate in game.ReadPlates())
            if ((!sunk.TryGetValue(plate.Handle, out var known) || known != plate) && game.SinkPlate(plate))
                sunk[plate.Handle] = plate;
    }

    /// <summary>Shows the zone again as found (the checkbox, Reset all); nothing when off. In another zone it is forgotten unwritten.</summary>
    public VoidExit Restore(string reason)
    {
        Restoring?.Invoke(reason);
        if (!On)
            return default;
        if (game.Territory != Territory)
        {
            warn?.Invoke($"The zone changed ({reason}): the hidden scenery was left to the zone.");
            return Drop(reason);
        }
        Leave(false, reason);
        var kept = new Dictionary<nint, (VoidKind Kind, ulong Key, bool Active)>(found);
        var plates = sunk.Values.ToList();
        var owned = Excluded?.Invoke();
        Forget();
        var shown = 0;
        var raised = 0;
        try
        {
            foreach (var instance in game.ReadInstances())
                if (kept.TryGetValue(instance.Address, out var entry) && Same(entry, instance) && entry.Active != instance.Active
                    && (owned == null || !owned.Contains(instance.Address)))
                {
                    game.SetActive(instance.Address, entry.Active);
                    shown++;
                }
        }
        catch (Exception e)
        {
            warn?.Invoke($"Showing the scenery again failed ({reason}): {e.GetType().Name}: {e.Message}");
        }
        try
        {
            if (plates.Count > 0)
            {
                var now = game.ReadPlates().ToHashSet();
                foreach (var plate in plates)
                    if (now.Contains(plate) && game.RaisePlate(plate))
                        raised++;
            }
        }
        catch (Exception e)
        {
            warn?.Invoke($"Raising the ground again failed ({reason}): {e.GetType().Name}: {e.Message}");
        }
        return new VoidExit(shown, raised, 0);
    }

    private static bool Same((VoidKind Kind, ulong Key, bool Active) entry, VoidInstance instance) => entry.Kind == instance.Kind && entry.Key == instance.Key;

    /// <summary>The world's exit: shown again on GPose end and unload, forgotten unwritten on a zone change and logout.</summary>
    public VoidExit Exit(WorldExit exit, string reason) => exit is WorldExit.ZoneChanged or WorldExit.Logout ? Drop(reason) : Restore(reason);

    /// <summary>Forgets everything kept, writing nothing; the count of entries forgotten.</summary>
    private VoidExit Drop(string reason)
    {
        if (On)
            Leave(true, reason);
        var dropped = found.Count + sunk.Count;
        Forget();
        return new VoidExit(0, 0, dropped);
    }

    /// <summary><see cref="Leaving"/>; a failure is warned about and the off still runs.</summary>
    private void Leave(bool dropped, string reason)
    {
        try
        {
            Leaving?.Invoke(dropped, reason);
        }
        catch (Exception e)
        {
            warn?.Invoke($"What goes before the void's off failed ({reason}): {e.GetType().Name}: {e.Message}");
        }
    }

    private void Forget()
    {
        found.Clear();
        sunk.Clear();
        On = false;
        Territory = 0;
        sinceSweep = 0;
    }
}
