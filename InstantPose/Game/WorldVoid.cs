namespace InstantPose.Game;

/// <summary>The layout instances the void hides: BG parts (buildings, rocks, props) and layout VFX.</summary>
internal enum VoidKind
{
    BgPart,
    Vfx,
}

/// <summary>What the void sinks by its culling handle: the terrain's ground tiles and water surfaces, and the grass manager's cells.</summary>
internal enum VoidPlateKind
{
    Terrain,
    Water,
    Grass,
}

/// <summary>
/// A layout instance as read now: its address (written only while it is in the maps just read), kind, key in its type's map
/// (<c>InstanceId &lt;&lt; 32 | SubId</c>; with the kind, what tells an address handed out again to another instance), <c>IsActive</c> and the
/// layout (active or global) whose maps list it.
/// </summary>
internal readonly record struct VoidInstance(nint Address, VoidKind Kind, ulong Key, bool Active, nint Layout);

/// <summary>
/// A layout's layer as read now: its address (written only right after it was read), its layout, its id and its <c>Flags</c>. While
/// <see cref="Reapply"/> is set the layer switches its instances back on every frame (measured live in Shirogane 2026-12-19); the other bits
/// aren't known and are never changed.
/// </summary>
internal readonly record struct VoidLayer(nint Address, nint Layout, uint Id, byte Flags)
{
    /// <summary>The flag bit the void clears on a layer that switches its instances back on, and sets again on the off.</summary>
    public const byte Reapply = 0x01;
}

/// <summary>A plate's or grass cell's culling handle and what it culls (the handle's +8), as read now.</summary>
internal readonly record struct VoidPlate(nint Handle, nint Plate, VoidPlateKind Kind);

/// <summary>
/// What a restore or drop did: instances made active again, plates and grass cells raised, entries forgotten unwritten, layers given their
/// <see cref="VoidLayer.Reapply"/> bit back and characters shown again.
/// </summary>
internal readonly record struct VoidExit(int Shown, int Raised, int Dropped, int Layers = 0, int Characters = 0);

/// <summary>The game's layout, terrain and grass as the void needs it (<c>VoidGame</c>). Framework thread only.</summary>
internal interface IVoidGame
{
    /// <summary>The zone now (<c>GameMain.CurrentTerritoryTypeId</c>), 0 without one.</summary>
    uint Territory { get; }

    /// <summary>Every BG part and layout VFX instance of the active and the global layout, read now; empty without a layout.</summary>
    IReadOnlyList<VoidInstance> ReadInstances();

    /// <summary><c>ILayoutInstance.SetActive</c> on an instance <see cref="ReadInstances"/> just gave; one switched off keeps its collision.</summary>
    void SetActive(nint address, bool active);

    /// <summary>The layer of the instance's layout whose instance map lists the instance's <c>InstanceId</c> (its key &gt;&gt; 32), read now; null when none does.</summary>
    VoidLayer? LayerOf(VoidInstance instance);

    /// <summary>Every layer of the active and the global layout, read now; empty without a layout.</summary>
    IReadOnlyList<VoidLayer> ReadLayers();

    /// <summary>Writes the <c>Flags</c> of a layer <see cref="LayerOf"/> or <see cref="ReadLayers"/> just gave.</summary>
    void SetLayerFlags(nint address, byte flags);

    /// <summary>Every terrain and water plate of the active layout's terrains with its culling handle, read now; empty without one.</summary>
    IReadOnlyList<VoidPlate> ReadPlates();

    /// <summary>Every loaded grass cell with its culling handle, read now; empty without grass in the zone or until <see cref="GrassReady"/>.</summary>
    IReadOnlyList<VoidPlate> ReadGrass();

    /// <summary>Submits the plate's or cell's own bounds moved far below the zone through the game's bounds update; false (nothing submitted) when its bounds are odd.</summary>
    bool SinkPlate(VoidPlate plate);

    /// <summary>Submits the plate's or cell's own bounds again, as its creation does; false (nothing submitted) when they are odd.</summary>
    bool RaisePlate(VoidPlate plate);

    /// <summary>Starts the plates' and the grass's game function scans in the background, once; never waits for them.</summary>
    void Prepare();

    /// <summary>Whether the scans have finished and every plate function was found exactly once: until then no plate is read or sunk.</summary>
    bool PlatesReady { get; }

    /// <summary>Why the plates can't be sunk (a game function wasn't found exactly once), or null: also null while the scans still run. Never waits.</summary>
    string? PlateProblem { get; }

    /// <summary>Whether the grass scans have finished and each was found exactly once: until then no grass cell is read or sunk.</summary>
    bool GrassReady { get; }

    /// <summary>Why the grass can't be sunk, or null: also null while the scans still run. Never waits.</summary>
    string? GrassProblem { get; }
}

/// <summary>
/// Void mode: the zone's scenery and the characters outside the actor list hidden on the client, leaving the actors, the sky and the fog, and put
/// back exactly (measured live in Empyreum 2026-12-14 and Shirogane 2026-12-19, the vault's Environment Time Weather and Lights, "Hiding the
/// zone"). GPose only.
/// <list type="bullet">
/// <item>On: every BG part and layout VFX instance that is active, in the active and the global layout, is switched off with its own
/// <c>SetActive(false)</c>, its <c>IsActive</c> before kept by address. Shared groups are never touched (their switch cascades to their children,
/// and switching them back on turns on children that were off), nor lights (the game switches them back on by itself).</item>
/// <item>An instance switched off here that a sweep finds active again came back: its layer (the one of its layout whose instance map lists its
/// <c>InstanceId</c>) switches it on every frame while the layer's <see cref="VoidLayer.Reapply"/> bit is set. That bit alone is cleared, the
/// layer kept by address with its layout and id, and the instance switched off again, which then holds (a blink of a sweep at most).</item>
/// <item>The ground and water: each plate's culling bounds re-submitted 10 km below the zone through the game's own bounds update, the plate's
/// X and Z kept, its handle kept. Skipped, with <see cref="PlateProblem"/>, when a game function for it wasn't found; the rest still hides.
/// The functions are scanned in the background (<see cref="Prepare"/>, the World editor's first draw, or the first on): until the scans are
/// done the instances hide and the plates wait for a sweep. The plate counts and the terrain's flags are never written.</item>
/// <item>The grass: each loaded grass cell sunk the same way through its own bounds update (<see cref="GrassProblem"/> when unavailable). Cells
/// reload with a new handle as the streaming focus moves: the sweep sinks each loaded cell whose handle and cell aren't sunk yet and forgets
/// sunk ones no longer loaded with that handle.</item>
/// <item>The characters (<see cref="VoidCharacters"/>), every framework tick while on: each one drawn that the actor list doesn't track is
/// hidden as the actor list hides one, and shown again on the off.</item>
/// <item>While on, every <see cref="SweepSeconds"/> in GPose: instances the game switched on again or streamed in are switched off and kept
/// the same way, and new plates and grass cells sunk; what was kept for an instance or a layer no longer in the maps is forgotten. Found on while
/// out of GPose (GPose's end missed its restore), the zone is shown again at once.</item>
/// <item>Off (the checkbox, Reset all, GPose end, the unload): the maps read again, and only instances still there whose <c>IsActive</c> now
/// differs from the one kept are written back; then each layer held still there at its address with its id gets its
/// <see cref="VoidLayer.Reapply"/> bit again (no other bit written), each plate and grass cell sunk that is still there gets its own bounds
/// again, and the characters are shown.</item>
/// <item>A zone change and logout forget it all unwritten (the layout and characters are gone), and so does an off in another zone than the on's.</item>
/// <item>The instances another feature owns (<see cref="Excluded"/>, the stage's spawned groups' children, which land in the global layout)
/// are never switched off or kept: the sweep and the off pass them by, and one the sweep had switched off before it was owned is forgotten
/// unwritten. Before any off, written or forgotten, <see cref="Leaving"/> runs first, so the stage goes before the
/// zone comes back.</item>
/// </list>
/// Not a <see cref="WorldParts"/> part: it holds per-instance state over its own game seam, not values the baseline reads. No game access: the
/// offline tests compile this file. Framework thread only.
/// </summary>
internal sealed class WorldVoid(IVoidGame game, Func<bool> gposing, Action<string>? warn = null, IVoidCharacterGame? characters = null)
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
    // Each plate and grass cell sunk, by its culling handle.
    private readonly Dictionary<nint, VoidPlate> sunk = [];
    // Each layer whose Reapply bit was cleared here: its layout and id, by address.
    private readonly Dictionary<nint, (nint Layout, uint Id)> held = [];
    private readonly VoidCharacters? people = characters == null ? null : new VoidCharacters(characters);
    private double sinceSweep;

    public bool On { get; private set; }

    /// <summary>The zone the void was switched on in; 0 while off.</summary>
    public uint Territory { get; private set; }

    /// <summary>The plates' problem once the scans have finished; null while they run or when none.</summary>
    public string? PlateProblem => game.PlateProblem;

    /// <summary>The grass's problem once its scans have finished; null while they run or when none.</summary>
    public string? GrassProblem => game.GrassProblem;

    /// <summary>Starts the plates' and the grass's scans in the background (the World editor's draw), so an on doesn't wait for them.</summary>
    public void Prepare() => game.Prepare();

    /// <summary>The instances of the kind switched off and kept.</summary>
    public int Hidden(VoidKind kind) => found.Values.Count(entry => entry.Kind == kind);

    /// <summary>The plates or grass cells of the kind sunk.</summary>
    public int Sunk(VoidPlateKind kind) => sunk.Values.Count(plate => plate.Kind == kind);

    /// <summary>The layers whose <see cref="VoidLayer.Reapply"/> bit was cleared here.</summary>
    public int LayersHeld => held.Count;

    /// <summary>The characters outside the actor list hidden here.</summary>
    public int CharactersHidden => people?.Count ?? 0;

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
        people?.Step();
        return null;
    }

    /// <summary>
    /// The session's tick, after the tracker's: while on and in GPose the characters outside the actor list are hidden every tick, and every
    /// <see cref="SweepSeconds"/> the scenery that came back is hidden again.
    /// </summary>
    public void Tick(double seconds)
    {
        if (!On)
            return;
        // GPose ended without its restore (an exit path that failed before it): the zone shown again now, not left hidden with no checkbox.
        if (!gposing())
        {
            var late = Restore("GPose ended");
            warn?.Invoke($"The void was still on after GPose ended: showed {late.Shown} instances and {late.Characters} characters, raised {late.Raised} plates.");
            return;
        }
        // The zone change's event normally drops it first; another zone's layout and characters are never written.
        if (game.Territory != Territory)
        {
            Drop("the zone changed");
            return;
        }
        // Every tick, so a character coming into view is hidden before the sweep's half second.
        people?.Step();
        sinceSweep += seconds;
        if (sinceSweep < SweepSeconds)
            return;
        sinceSweep = 0;
        Sweep();
    }

    /// <summary>
    /// Switches off each active instance (keeping what it was, unless kept already; one that came back has its layer's re-apply bit cleared
    /// first), forgets what was kept for addresses the maps no longer list, and sinks each plate and grass cell not sunk yet once the scans are done.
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
            // Switched off here and active again: its layer switches it on every frame.
            else
                Hold(instance);
            game.SetActive(instance.Address, false);
        }
        // Streamed out: nothing to write back to, so the counts don't grow as the zone streams.
        foreach (var gone in found.Keys.Where(address => !listed.Contains(address)).ToList())
            found.Remove(gone);
        if (held.Count > 0)
        {
            var layers = game.ReadLayers().Select(layer => (layer.Address, layer.Layout, layer.Id)).ToHashSet();
            foreach (var gone in held.Where(pair => !layers.Contains((pair.Key, pair.Value.Layout, pair.Value.Id))).Select(pair => pair.Key).ToList())
                held.Remove(gone);
        }
        if (game.PlatesReady)
            foreach (var plate in game.ReadPlates())
                if ((!sunk.TryGetValue(plate.Handle, out var known) || known != plate) && game.SinkPlate(plate))
                    sunk[plate.Handle] = plate;
        if (game.GrassReady)
            SinkGrass();
    }

    /// <summary>The instance's layer, when it has the <see cref="VoidLayer.Reapply"/> bit: only that bit cleared, the layer kept.</summary>
    private void Hold(VoidInstance instance)
    {
        if (game.LayerOf(instance) is not { } layer || (layer.Flags & VoidLayer.Reapply) == 0)
            return;
        game.SetLayerFlags(layer.Address, (byte)(layer.Flags & ~VoidLayer.Reapply));
        held[layer.Address] = (layer.Layout, layer.Id);
    }

    /// <summary>Forgets each grass cell sunk that isn't loaded with its handle any more (it reloads with a new one), then sinks each loaded cell not sunk.</summary>
    private void SinkGrass()
    {
        var cells = game.ReadGrass();
        var loaded = cells.ToHashSet();
        foreach (var gone in sunk.Where(pair => pair.Value.Kind == VoidPlateKind.Grass && !loaded.Contains(pair.Value)).Select(pair => pair.Key).ToList())
            sunk.Remove(gone);
        foreach (var cell in cells)
            if ((!sunk.TryGetValue(cell.Handle, out var known) || known != cell) && game.SinkPlate(cell))
                sunk[cell.Handle] = cell;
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
        var layers = new Dictionary<nint, (nint Layout, uint Id)>(held);
        var owned = Excluded?.Invoke();
        Forget();
        var shown = 0;
        var raised = 0;
        var relinked = 0;
        var revealed = 0;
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
        // After the instances: a layer re-applying again switches on only what is now as found.
        try
        {
            if (layers.Count > 0)
                foreach (var layer in game.ReadLayers())
                    if (layers.TryGetValue(layer.Address, out var was) && was == (layer.Layout, layer.Id) && (layer.Flags & VoidLayer.Reapply) == 0)
                    {
                        game.SetLayerFlags(layer.Address, (byte)(layer.Flags | VoidLayer.Reapply));
                        relinked++;
                    }
        }
        catch (Exception e)
        {
            warn?.Invoke($"Giving the layers back their re-apply failed ({reason}): {e.GetType().Name}: {e.Message}");
        }
        try
        {
            if (plates.Count > 0)
            {
                var now = game.ReadPlates().ToHashSet();
                if (plates.Any(plate => plate.Kind == VoidPlateKind.Grass))
                    now.UnionWith(game.ReadGrass());
                foreach (var plate in plates)
                    if (now.Contains(plate) && game.RaisePlate(plate))
                        raised++;
            }
        }
        catch (Exception e)
        {
            warn?.Invoke($"Raising the ground again failed ({reason}): {e.GetType().Name}: {e.Message}");
        }
        try
        {
            revealed = people?.Restore() ?? 0;
        }
        catch (Exception e)
        {
            warn?.Invoke($"Showing the characters again failed ({reason}): {e.GetType().Name}: {e.Message}");
        }
        return new VoidExit(shown, raised, 0, relinked, revealed);
    }

    private static bool Same((VoidKind Kind, ulong Key, bool Active) entry, VoidInstance instance) => entry.Kind == instance.Kind && entry.Key == instance.Key;

    /// <summary>The world's exit: shown again on GPose end and unload, forgotten unwritten on a zone change and logout.</summary>
    public VoidExit Exit(WorldExit exit, string reason) => exit is WorldExit.ZoneChanged or WorldExit.Logout ? Drop(reason) : Restore(reason);

    /// <summary>Forgets everything kept, writing nothing; the count of entries forgotten.</summary>
    private VoidExit Drop(string reason)
    {
        if (On)
            Leave(true, reason);
        var dropped = found.Count + sunk.Count + held.Count + CharactersHidden;
        people?.Forget();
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

    // The characters aren't forgotten here: the off shows them (VoidCharacters.Restore forgets them first), the drop forgets them.
    private void Forget()
    {
        found.Clear();
        sunk.Clear();
        held.Clear();
        On = false;
        Territory = 0;
        sinceSweep = 0;
    }
}
