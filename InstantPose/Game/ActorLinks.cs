using System.Text.Json.Nodes;

namespace InstantPose.Game;

/// <summary>Where an actor's toggles go (p7-map row P7.8): Instant Pose's own memory writes (the default) or Glamourer.</summary>
internal enum LookRoute
{
    Memory,
    Plugins,
}

internal enum LinkPlugin
{
    Penumbra,
    Glamourer,
    CustomizePlus,
}

/// <summary>The player Glamourer and Customize+ tie an actor to: the name they key its state by, and whether it is you.</summary>
internal readonly record struct LinkIdentity(string Name, bool You);

/// <summary>The game reads <see cref="ActorLinks"/> needs (<c>LinkGame</c>). Framework thread only.</summary>
internal interface ILinkGame
{
    bool InGPose { get; }

    /// <summary>The tracked GPose actor at the index while it still sits there, or null.</summary>
    LookActor? Tracked(int objectIndex);

    bool Exists(LookActor actor);

    /// <summary>The player whose identity Glamourer and Customize+ give the actor (Penumbra's cutscene parent, else itself); null when it isn't a player or can't be read.</summary>
    LinkIdentity? Identity(LookActor actor);

    /// <summary>Asks Penumbra to redraw the actor; false when Penumbra isn't there.</summary>
    bool Redraw(LookActor actor);
}

/// <summary>Glamourer's calls for the panels and the route (<c>GlamourerStates</c>). Nothing throws. Framework thread only.</summary>
internal interface ILinkLooks
{
    bool Available { get; }

    /// <summary>The object's Glamourer state, in Glamourer's own base64 (Glamourer makes one when the identity has none).</summary>
    (LinkOutcome Outcome, string? State) Read(int objectIndex);

    /// <summary>A saved design on the object, once (no lock); Missing when Glamourer has no such design.</summary>
    LinkOutcome ApplyDesignOnce(int objectIndex, Guid design);

    /// <summary>A state read before put back on the object, once (no lock).</summary>
    LinkOutcome Restore(int objectIndex, string state);

    /// <summary>A state read before put back on the player states Glamourer holds under the name, with no object index.</summary>
    LinkOutcome RestoreByName(string name, string state);

    /// <summary>One of Glamourer's meta states (<see cref="ActorLinks.GlamourerMeta"/>) on the object, once (no lock).</summary>
    LinkOutcome SetMeta(int objectIndex, ulong flag, bool value);
}

/// <summary>Customize+'s calls for the panels (<c>CustomizePlusProfiles</c>): temporary profiles only. Nothing throws. Framework thread only.</summary>
internal interface ILinkProfiles
{
    bool Available { get; }

    (LinkOutcome Outcome, string? Profile) ReadProfile(Guid profile);

    (LinkOutcome Outcome, Guid? Temporary) Apply(int objectIndex, string profile);

    LinkOutcome Remove(Guid temporary);
}

/// <summary>The panels' changes on our own spawns, which <see cref="ActorSpawns"/> undoes at their delete. Framework thread only.</summary>
internal interface ISpawnLinks
{
    bool Owns(int objectIndex);

    /// <summary>
    /// Whether our spawn at the index is a GPose Together stand-in that follows its source (<see cref="ActorSpawns.Follow"/>): Penumbra ties it
    /// to the real player, whom Glamourer and Customize+ follow too, so a call by its index lands on that player. Another spawn Penumbra ties
    /// elsewhere (you, say) keeps the route, its changes recorded and put back under that identity.
    /// </summary>
    bool FollowsSource(int objectIndex);

    /// <summary>The spawn's collection (null: back to the name's own); whether the assignment changed, so the spawn wants a redraw, and why not.</summary>
    (bool Changed, string? Problem) SetCollection(int objectIndex, PartnerLink? collection);

    /// <summary>A design on the spawn (null: back to its state before the first pick); why not, or null.</summary>
    string? SetDesign(int objectIndex, PartnerLink? design);

    /// <summary>A profile on the spawn as a temporary one (null: back to the one it had before the first pick); why not, or null.</summary>
    string? SetProfile(int objectIndex, PartnerLink? profile);

    /// <summary>An MCDF file on the spawn, which takes the load's folder (P7.9); whether it went on, so the spawn wants a redraw, and why not.</summary>
    (bool Applied, string? Problem) ApplyMcdf(int objectIndex, McdfLoad load);

    /// <summary>Whether our spawn at the index carries an MCDF file now.</summary>
    bool HasMcdf(int objectIndex);

    /// <summary>Whether the state our spawn at the index had before its first design is kept, for the design taken off.</summary>
    bool HasDesign(int objectIndex);
}

/// <summary>The toggles the plugins route sent, as they were sent: what Glamourer shows, which the game's own flags don't say.</summary>
/// <param name="Named">The toggles sent.</param>
/// <param name="Set">Those of them sent as set: hidden, or the visor toggled.</param>
/// <param name="Hat">While the hat is hidden, the one under the head slot drawn empty.</param>
/// <param name="HatChanged">Whether that hat was put on here, before the hide or since, so Glamourer shows the one from before.</param>
internal readonly record struct SentToggles(LookFields Named, LookFields Set, LookGear Hat, bool HatChanged)
{
    public bool HatHidden => Of(LookFields.HatHidden, false);

    /// <summary>The toggle as sent, else as <paramref name="read"/>.</summary>
    public bool Of(LookFields toggle, bool read) => (Named & toggle) != 0 ? (Set & toggle) != 0 : read;

    public SentToggles With(LookFields toggle, bool set) => this with { Named = Named | toggle, Set = set ? Set | toggle : Set & ~toggle };
}

/// <summary>
/// One change Instant Pose made to a plugin's state on an actor that isn't its spawn, with what puts it back: Glamourer's state of the identity
/// as read just before the first change (<see cref="Prior"/>), or the temporary Customize+ profile made (<see cref="Temporary"/>). One record
/// per plugin and identity: every later change to the same identity adds to it, and one put back undoes them all.
/// </summary>
internal sealed class LinkRecord(LinkPlugin plugin, LinkIdentity identity, long order, string? prior)
{
    public LinkPlugin Plugin { get; } = plugin;

    public LinkIdentity Identity { get; } = identity;

    /// <summary>When it was made: the put backs run newest first.</summary>
    public long Order { get; } = order;

    /// <summary>The actors changed under the identity; the put back goes by index only through one still the same, else by the name.</summary>
    public List<LookActor> Actors { get; } = [];

    public string? Prior { get; } = prior;

    public Guid? Temporary { get; set; }

    /// <summary>The design or profile picked last, by name.</summary>
    public string? Picked { get; set; }

    /// <summary>The toggles the plugins route sent through it.</summary>
    public LookFields Toggles { get; set; }

    /// <summary>The toggles sent since the last design.</summary>
    public SentToggles Sent { get; set; }

    /// <summary>On our spawn with a design, those sent before its first one: the state put back as the design comes off holds them.</summary>
    public SentToggles SentBefore { get; set; }
}

/// <summary>
/// The Appearance window's plugin panels and the per-actor route (p7-map row P7.8): a Penumbra collection, a Glamourer design and a Customize+
/// profile on any tracked GPose actor (200 on), after Brio's <c>UI/Controls/Editors/AppearanceEditorCommon.cs</c> with
/// <c>Capabilities/Actor/ActorAppearanceCapability.cs</c> and its <c>IPC/*</c> services (the redraw after a collection change, a design
/// applied with Glamourer's design default flags, Once with equipment and customization, which Glamourer 1.7.1.3 records as a manual
/// change, as an edit in its own window is, never as a fixed one that holds against the game's changes), and Ktisis's
/// <c>Interface/Components/Chara/PluginDataEditorTab.cs</c> with its <c>Interop/Ipc/*</c> providers (GPL-3.0). On our own spawns every change
/// goes through <see cref="ISpawnLinks"/>, undone with the spawn (the collection through <see cref="SpawnAssignments"/>, then redrawn by
/// Penumbra <see cref="ActorSpawns.CollectionFrames"/> later). On every other actor, your GPose copy included (which is you to the three plugins), each
/// change is recorded with what puts it back: Glamourer's state read just before the first change, applied again once (no lock) by index
/// while an actor changed is still the same one there, else by the player's name with no index; a Customize+ temporary profile, removed by its
/// id. Penumbra is refused there: its only way to put another collection on that actor is a saved individual assignment on your name, whose
/// put back needs an index Instant Pose never writes (below 200 once GPose is gone). The route sends the hat, visor, weapon and Viera ear
/// toggles of an actor switched to plugins through Glamourer's meta states, recorded the same way; every other edit stays on memory
/// (<see cref="Capabilities"/>); never on a GPose Together stand-in that follows its source (<see cref="ISpawnLinks.FollowsSource"/>),
/// whose calls would land on the real player, so its toggles stay on memory. The put backs run newest first, each once (dropped before
/// its calls), on GPose's end, an unload, a zone change and logout, and when the last actor of a record goes; a plugin gone or changed is a
/// warning, its record dropped. A plugin switched off in Settings (<see cref="PluginSwitches"/>, P8.7a) takes no new change (a design, a
/// profile, toggles, the route to plugins), refused with why; every put back still runs. No game access: the offline tests compile this file. Framework thread only.
/// </summary>
/// <param name="lookPut">Told each actor, not one of our spawns, a whole Glamourer look went on: a design, or the state from before it put back by the user.</param>
/// <param name="drawHat">Draws a hat put on here, once it shows again (<see cref="ActorAppearances.DrawHat"/>).</param>
/// <param name="ownHat">Whether a look change here put the hat on the actor (<see cref="ActorAppearances.OwnHat"/>): Glamourer doesn't know it.</param>
internal sealed class ActorLinks(ILinkGame game, ILinkLooks looks, ILinkProfiles profiles, ISpawnLinks spawns, Action<string>? warn = null,
    Func<int, bool>? memoryChanged = null, Func<int, bool>? redrawing = null, PluginSwitches? switches = null, Action<int>? lookPut = null,
    Action<int, LookGear>? drawHat = null, Func<int, LookGear, bool>? ownHat = null)
{
    public const string NotGPosing = "Plugin changes only work in GPose.";
    public const string NoGlamourer = "Glamourer isn't loaded or its version isn't supported.";
    public const string NoCustomizePlus = "Customize+ isn't loaded or its version isn't supported.";

    public const string PenumbraRefused =
        "Collections can only be changed on spawned actors. On other actors Penumbra would save the change to the player's name, " +
        "and it might not be restored after GPose.";

    public const string LinkedSpawn =
        "Penumbra links this spawn to another player (a stand-in to the player it stands in for), so plugin changes would land on that player.";

    public const string YouWarning =
        "This changes your real Glamourer and Customize+ state until GPose ends. Penumbra isn't changed on this actor.";

    /// <summary>Frames a redraw for a changed collection waits behind one of Instant Pose's own, before it is given up.</summary>
    public const int RedrawWaitFrames = 100;

    private static readonly LookFields[] ToggleOrder = [LookFields.HatHidden, LookFields.VisorToggled, LookFields.WeaponHidden, LookFields.VieraEarsHidden];

    /// <summary>
    /// What the plugins route sends where, and why (p7-map row P7.8). Customize+ scales bones, so it takes none of these edits.
    /// </summary>
    public static readonly (string Edit, string Where, string Why)[] Capabilities =
    [
        ("Hat, visor, weapon and Viera ear toggles", "Glamourer", "Glamourer keeps them on."),
        ("Customize (race, face, colours...)", "memory", "Not supported through Glamourer."),
        ("Gear, weapons and dyes", "memory", "Glamourer takes items, not models."),
        ("Glasses", "memory", "Not supported through Glamourer."),
        ("Model id", "memory", "Glamourer only takes playable races."),
        ("Transparency, tints and wetness", "memory", "Glamourer can't set these amounts."),
        ("Shader colours", "memory", "Not supported through Glamourer."),
    ];

    private readonly List<LinkRecord> records = [];
    // The actors switched to the plugins route, by index; another actor at the index is on memory.
    private readonly Dictionary<int, LookActor> routes = [];
    // Our spawns whose collection changed, waiting for their Penumbra redraw: frames left, and frames waited behind a redraw of ours.
    private readonly List<(LookActor Actor, int Frames, int Waited)> pending = [];
    private long order;

    public IReadOnlyList<LinkRecord> Records => records;

    /// <summary>The spawns waiting for their redraw after a collection change.</summary>
    public int PendingRedraws => pending.Count;

    /// <summary>Whether the spawn at the index waits for its Penumbra redraw after a collection or MCDF change (a scene load waits on it).</summary>
    public bool RedrawPending(int objectIndex) => pending.Any(wait => wait.Actor.ObjectIndex == objectIndex);

    /// <summary>The records of the tracked actor at the index, newest first.</summary>
    public IReadOnlyList<LinkRecord> RecordsOf(int objectIndex) =>
        game.Tracked(objectIndex) is { } actor ? [.. records.Where(record => record.Actors.Contains(actor)).OrderByDescending(record => record.Order)] : [];

    /// <summary>The plugins route's and memory's part of a look change asked for on an actor with <paramref name="route"/>.</summary>
    public static (LookFields Plugins, LookFields Memory) Split(LookFields asked, LookRoute route)
    {
        var plugins = route == LookRoute.Plugins ? asked & LookFields.Toggles : LookFields.None;
        return (plugins, asked & ~plugins);
    }

    /// <summary>
    /// Glamourer's meta state for a toggle and its value for the look (Glamourer.Api 2.8 <c>MetaFlag</c>: HatState 2, VisorState 4,
    /// WeaponState 8, EarState 16; true shows the hat, weapon and ears, and toggles the visor).
    /// </summary>
    public static (ulong Flag, bool Value) GlamourerMeta(LookFields toggle, ActorLook look) => GlamourerMeta(toggle, toggle switch
    {
        LookFields.HatHidden => look.HatHidden,
        LookFields.VisorToggled => look.VisorToggled,
        LookFields.WeaponHidden => look.WeaponHidden,
        LookFields.VieraEarsHidden => look.VieraEarsHidden,
        _ => throw new ArgumentOutOfRangeException(nameof(toggle), toggle, "Not one toggle."),
    });

    // For the toggle's own value in a look.
    private static (ulong Flag, bool Value) GlamourerMeta(LookFields toggle, bool set) => toggle switch
    {
        LookFields.HatHidden => (2, !set),
        LookFields.VisorToggled => (4, set),
        LookFields.WeaponHidden => (8, !set),
        _ => (16, !set),
    };

    /// <summary>
    /// <paramref name="look"/> with the toggles as the plugins route last sent them for the actor. Glamourer hides a hat or weapon without the
    /// game's flag, so the look read from the game still says shown; a button that read only that could hide and never show again. For showing
    /// and flipping the toggles only: the setter compares against the look as read. The look itself for an actor on memory or with nothing sent.
    /// </summary>
    public ActorLook AsSent(int objectIndex, ActorLook look)
    {
        if (Routed(objectIndex) is not { Sent: { Named: not LookFields.None } sent })
            return look;
        return look with
        {
            HatHidden = sent.Of(LookFields.HatHidden, look.HatHidden),
            VisorToggled = sent.Of(LookFields.VisorToggled, look.VisorToggled),
            WeaponHidden = sent.Of(LookFields.WeaponHidden, look.WeaponHidden),
            VieraEarsHidden = sent.Of(LookFields.VieraEarsHidden, look.VieraEarsHidden),
        };
    }

    /// <summary>The hat the route had Glamourer hide on the actor: as it was drawn then, or as changed since (<see cref="HatUnder"/>). Null when none is hidden.</summary>
    public LookGear? HiddenHat(int objectIndex) => Routed(objectIndex) is { Sent: { HatHidden: true } sent } ? sent.Hat : null;

    /// <summary>The hidden hat was changed: <paramref name="hat"/> is the one to draw once it shows again.</summary>
    public void HatUnder(int objectIndex, LookGear hat)
    {
        if (Routed(objectIndex) is { Sent.HatHidden: true } record)
            record.Sent = record.Sent with { Hat = hat, HatChanged = true };
    }

    private LinkRecord? Routed(int objectIndex) =>
        RouteOf(objectIndex) == LookRoute.Plugins && routes.TryGetValue(objectIndex, out var actor) ? Glamoured(actor) : null;

    private LinkRecord? Glamoured(LookActor actor) => records.Find(record => record.Plugin == LinkPlugin.Glamourer && record.Actors.Contains(actor));

    /// <summary>The guard for every change: an index from 200, in GPose, a tracked actor still there; or why not.</summary>
    public (LookActor? Actor, string? Problem) Resolve(int objectIndex)
    {
        if (!GPoseIndices.InRange(objectIndex))
            return (null, "Only GPose actors can be changed, never your real character or others in the world.");
        if (!game.InGPose)
            return (null, NotGPosing);
        if (game.Tracked(objectIndex) is not { } actor || !game.Exists(actor))
            return (null, "The actor is gone.");
        return (actor, null);
    }

    public LookRoute RouteOf(int objectIndex) =>
        routes.TryGetValue(objectIndex, out var actor) && game.Tracked(objectIndex) == actor ? LookRoute.Plugins : LookRoute.Memory;

    /// <summary>
    /// Switches the actor's route. To plugins: refused without Glamourer, for an actor Glamourer can't tie to a player, and while Instant
    /// Pose's own memory changes stand on it (memory and Glamourer would both hold the toggles). To memory: refused while Glamourer holds
    /// toggles the route sent for it. Why not, or null.
    /// </summary>
    public string? SetRoute(int objectIndex, LookRoute route)
    {
        var (resolved, problem) = Resolve(objectIndex);
        if (resolved is not { } actor)
            return problem;
        if (RouteOf(objectIndex) == route)
            return null;
        if (route == LookRoute.Plugins)
        {
            if (!looks.Available)
                return NoGlamourer;
            if (switches?.Refused(LinkPlugin.Glamourer, "the toggles stay on memory.") is { } off)
                return off;
            if (spawns.FollowsSource(objectIndex))
                return LinkedSpawn;
            if (game.Identity(actor) == null)
                return "Glamourer can't link this actor to a player, so its toggles stay on memory.";
            if (memoryChanged?.Invoke(objectIndex) == true)
                return "This actor has look changes made here. Restore them first, so memory and Glamourer don't both hold the toggles.";
            routes[objectIndex] = actor;
            return null;
        }
        if (records.Any(record => record.Toggles != LookFields.None && record.Actors.Contains(actor)))
            return "Glamourer holds toggles sent for this actor. Restore Glamourer first.";
        routes.Remove(objectIndex);
        return null;
    }

    /// <summary>Penumbra's collection: on our spawns only (null: back to the name's own), redrawn once Penumbra has it. Why not, or null.</summary>
    public string? SetCollection(int objectIndex, PartnerLink? collection)
    {
        var (resolved, problem) = Resolve(objectIndex);
        if (resolved is not { } actor)
            return problem;
        if (!spawns.Owns(objectIndex))
            return PenumbraRefused;
        var (changed, refused) = spawns.SetCollection(objectIndex, collection);
        if (changed)
        {
            pending.RemoveAll(wait => wait.Actor.ObjectIndex == objectIndex);
            pending.Add((actor, ActorSpawns.CollectionFrames, 0));
        }
        return refused;
    }

    /// <summary>
    /// An MCDF file on our spawn (P7.9, <see cref="ActorSpawns.ApplyMcdf"/>, which refuses any other actor), then redrawn by Penumbra once its
    /// temporary collection is built, as after a collection change. Whether it went on, and why not or what was left out.
    /// </summary>
    public (bool Applied, string? Problem) ApplyMcdf(int objectIndex, McdfLoad load)
    {
        // A file that fails after an earlier one was dropped still wants the redraw: the spawn would otherwise keep the earlier file's look.
        var had = spawns.HasMcdf(objectIndex);
        var (applied, problem) = spawns.ApplyMcdf(objectIndex, load);
        if ((applied || had) && game.Tracked(objectIndex) is { } actor)
        {
            // The file's look can hold toggles of its own, and no design is left to take off.
            if (Glamoured(actor) is { } record)
                record.Sent = record.SentBefore = default;
            pending.RemoveAll(wait => wait.Actor.ObjectIndex == objectIndex);
            pending.Add((actor, ActorSpawns.CollectionFrames, 0));
        }
        return (applied, problem);
    }

    /// <summary>
    /// The Glamourer state of our spawn at the index was dropped for a look edit (<see cref="ActorSpawns.DropLook"/>), and the toggles sent for it
    /// with it: they are sent again. With Glamourer switched off since, they are forgotten, as nothing holds them any more.
    /// </summary>
    public void SendAgain(int objectIndex)
    {
        if (game.Tracked(objectIndex) is not { } actor || Glamoured(actor) is not { } record)
            return;
        if (switches?.Allowed(LinkPlugin.Glamourer) == false)
        {
            record.Sent = default;
            return;
        }
        foreach (var toggle in ToggleOrder.Where(toggle => (record.Sent.Named & toggle) != 0))
        {
            var (flag, value) = GlamourerMeta(toggle, record.Sent.Of(toggle, false));
            if (looks.SetMeta(objectIndex, flag, value) is { Status: not (LinkStatus.Done or LinkStatus.Nothing) } refused)
                warn?.Invoke($"Object {objectIndex}: Glamourer didn't keep {ActorLook.Describe(toggle)} ({Describe(refused, "Glamourer")}).");
        }
    }

    private void TellLookPut(LinkRecord record)
    {
        if (record.Plugin == LinkPlugin.Glamourer)
            foreach (var actor in record.Actors.Where(actor => !spawns.Owns(actor.ObjectIndex)))
                lookPut?.Invoke(actor.ObjectIndex);
    }

    /// <summary>A Glamourer design on the actor, once and unlocked; null puts Glamourer back as it was. Why not, or null.</summary>
    public string? SetDesign(int objectIndex, PartnerLink? design)
    {
        var (resolved, problem) = Resolve(objectIndex);
        if (resolved is not { } actor)
            return problem;
        if (spawns.Owns(objectIndex))
        {
            var had = spawns.HasDesign(objectIndex);
            var refusal = spawns.SetDesign(objectIndex, design);
            if (Glamoured(actor) is { } held)
            {
                if (!had && spawns.HasDesign(objectIndex))
                    held.SentBefore = held.Sent;
                if (refusal == null)
                    held.Sent = design == null ? held.SentBefore : AfterDesign(objectIndex, held.Sent);
                if (refusal == null && design == null)
                    held.SentBefore = default;
            }
            return refusal;
        }
        if (design == null)
            return Revert(objectIndex, LinkPlugin.Glamourer);
        var (record, fresh, refused) = Begin(LinkPlugin.Glamourer, actor);
        if (record == null)
            return refused;
        var outcome = looks.ApplyDesignOnce(objectIndex, design.Id);
        if (outcome.Status is LinkStatus.Done or LinkStatus.Nothing)
        {
            record.Picked = design.Name;
            record.Sent = AfterDesign(objectIndex, record.Sent);
            TellLookPut(record);
            return null;
        }
        Abandon(record, fresh);
        return outcome.Status == LinkStatus.Missing
            ? $"Design \"{design.Name}\" no longer exists."
            : $"Glamourer couldn't apply the design \"{design.Name}\" ({Describe(outcome, "Glamourer")}).";
    }

    /// <summary>
    /// The toggles in <paramref name="sent"/> as Glamourer holds them once a design went on, which sets only those it applies; none when its
    /// state can't be read. The hat under a hidden one stays the one known, as the state names an item, not its model.
    /// </summary>
    private SentToggles AfterDesign(int objectIndex, SentToggles sent)
    {
        var after = new SentToggles { Hat = sent.HatHidden ? sent.Hat : default };
        if (sent.Named == LookFields.None || looks.Read(objectIndex).State is not { } state || LookColours.Open(state)?["Equipment"] is not JsonObject gear)
            return after with { Hat = default };
        foreach (var toggle in ToggleOrder.Where(toggle => (sent.Named & toggle) != 0))
        {
            var (name, value) = toggle switch
            {
                LookFields.HatHidden => ("Hat", "Show"),
                LookFields.VisorToggled => ("Visor", "IsToggled"),
                LookFields.WeaponHidden => ("Weapon", "Show"),
                _ => ("VieraEars", "Show"),
            };
            if ((gear[name] as JsonObject)?[value] is JsonValue held && held.TryGetValue(out bool on))
                after = after.With(toggle, toggle == LookFields.VisorToggled ? on : !on);
        }
        return after;
    }

    /// <summary>A Customize+ profile on the actor as a temporary one; null takes ours off. Why not, or null.</summary>
    public string? SetProfile(int objectIndex, PartnerLink? profile)
    {
        var (resolved, problem) = Resolve(objectIndex);
        if (resolved is not { } actor)
            return problem;
        if (spawns.Owns(objectIndex))
            return spawns.SetProfile(objectIndex, profile);
        if (profile == null)
            return Revert(objectIndex, LinkPlugin.CustomizePlus);
        if (!profiles.Available)
            return NoCustomizePlus;
        if (switches?.Refused(LinkPlugin.CustomizePlus) is { } off)
            return off;
        var (read, json) = profiles.ReadProfile(profile.Id);
        if (read.Status != LinkStatus.Done || json == null)
            return read.Status is LinkStatus.Missing or LinkStatus.Nothing
                ? $"Profile \"{profile.Name}\" no longer exists."
                : $"Customize+ couldn't read the profile \"{profile.Name}\" ({Describe(read, "Customize+")}).";
        var (record, fresh, refused) = Begin(LinkPlugin.CustomizePlus, actor);
        if (record == null)
            return refused;
        var (outcome, temporary) = profiles.Apply(objectIndex, json);
        if (temporary is not { } made)
        {
            Abandon(record, fresh);
            return $"Customize+ couldn't apply the profile \"{profile.Name}\" ({Describe(outcome, "Customize+")}).";
        }
        // Customize+ keeps one temporary profile per player, so the one before was replaced; removed by its id all the same.
        var before = record.Temporary;
        record.Temporary = made;
        record.Picked = profile.Name;
        if (before is { } old && old != made && profiles.Remove(old) is { Status: not (LinkStatus.Done or LinkStatus.Nothing) } removed)
            warn?.Invoke($"Customize+ couldn't remove the temporary profile it had for {record.Identity.Name} before ({Describe(removed, "Customize+")}).");
        return null;
    }

    /// <summary>
    /// The plugins route's part of a look change: each toggle in <paramref name="fields"/> sent to Glamourer as <paramref name="target"/> has
    /// it, recorded as a design is. <paramref name="worn"/>: the hat drawn now, when it isn't the target's. Why not, or null; a toggle Glamourer
    /// took stays recorded when a later one fails.
    /// </summary>
    public string? SetToggles(int objectIndex, ActorLook target, LookFields fields, LookGear? worn = null)
    {
        fields &= LookFields.Toggles;
        if (fields == LookFields.None)
            return null;
        var (resolved, problem) = Resolve(objectIndex);
        if (resolved is not { } actor)
            return problem;
        var (record, fresh, refused) = Begin(LinkPlugin.Glamourer, actor);
        if (record == null)
            return refused;
        var failed = new List<string>();
        foreach (var toggle in ToggleOrder)
        {
            if ((fields & toggle) == 0)
                continue;
            var (flag, value) = GlamourerMeta(toggle, target);
            var outcome = looks.SetMeta(objectIndex, flag, value);
            if (outcome.Status is LinkStatus.Done or LinkStatus.Nothing)
            {
                record.Toggles |= toggle;
                // The hat, weapon and ears are sent as shown, the look says hidden.
                var set = toggle == LookFields.VisorToggled ? value : !value;
                var before = record.Sent;
                record.Sent = before.With(toggle, set);
                if (toggle == LookFields.HatHidden && set && !before.HatHidden)
                {
                    var hat = worn ?? target.Gear[GearSlot.Head];
                    record.Sent = record.Sent with { Hat = hat, HatChanged = ownHat?.Invoke(objectIndex, hat) == true };
                }
                else if (toggle == LookFields.HatHidden && !set && before is { HatHidden: true, HatChanged: true })
                    drawHat?.Invoke(objectIndex, before.Hat);
            }
            else
                failed.Add($"{ActorLook.Describe(toggle)} ({Describe(outcome, "Glamourer")})");
        }
        if (record.Toggles == LookFields.None && record.Picked == null)
            Abandon(record, fresh);
        return failed.Count > 0 ? $"Glamourer didn't apply {string.Join(", ", failed)}." : null;
    }

    /// <summary>
    /// Puts back what Instant Pose changed in <paramref name="plugin"/> (every plugin with null) for the actor, newest first; our spawns'
    /// panel changes go back through their own pickers. Why not, or what failed, or null.
    /// </summary>
    public string? Revert(int objectIndex, LinkPlugin? plugin = null)
    {
        var (resolved, problem) = Resolve(objectIndex);
        if (resolved is not { } actor)
            return problem;
        var mine = records.Where(record => record.Actors.Contains(actor) && (plugin == null || record.Plugin == plugin)).OrderByDescending(record => record.Order).ToList();
        if (mine.Count == 0)
            return $"There's no {(plugin == null ? "plugin" : Name(plugin.Value))} state to restore on this actor.";
        var failed = PutBack(mine, TellLookPut);
        return failed.Count > 0 ? string.Join(" ", failed) : null;
    }

    /// <summary>
    /// The tracker stopped tracking the actor at the index: its route and its spawn's redraw are forgotten, and a record left with no actor
    /// is put back at once by name (no index: the slot may hold another actor now).
    /// </summary>
    public void ActorGone(int objectIndex)
    {
        routes.Remove(objectIndex);
        pending.RemoveAll(wait => wait.Actor.ObjectIndex == objectIndex);
        var emptied = new List<LinkRecord>();
        foreach (var record in records)
            if (record.Actors.RemoveAll(actor => actor.ObjectIndex == objectIndex) > 0 && record.Actors.Count == 0)
                emptied.Add(record);
        if (emptied.Count > 0)
            PutBack([.. emptied.OrderByDescending(record => record.Order)]);
    }

    /// <summary>
    /// The exit path (GPose's end, an unload, a zone change or logout; never while the framework unloads, which the caller checks): the routes
    /// and waiting redraws forgotten, then every record put back, newest first, by index only through an actor still the same, else by name.
    /// How many records it put back or dropped.
    /// </summary>
    public int Exit(LookExit exit)
    {
        routes.Clear();
        pending.Clear();
        if (records.Count == 0)
            return 0;
        var all = records.OrderByDescending(record => record.Order).ToList();
        // Each failure is warned of by the put back.
        PutBack(all);
        return all.Count;
    }

    /// <summary>
    /// Each frame, after the spawns' and the looks' steps. Out of GPose, the exit runs for whatever is left (the GPose-end exit may not have
    /// run). In GPose, a spawn whose collection changed is redrawn by Penumbra once its frames ran out, after any redraw of ours on it.
    /// </summary>
    public void Step()
    {
        if (!game.InGPose)
        {
            if (records.Count > 0 || routes.Count > 0 || pending.Count > 0)
                Exit(LookExit.GPoseEnded);
            return;
        }
        for (var i = pending.Count - 1; i >= 0; i--)
        {
            var (actor, frames, waited) = pending[i];
            if (!game.Exists(actor))
            {
                pending.RemoveAt(i);
                continue;
            }
            if (frames > 1)
            {
                pending[i] = (actor, frames - 1, waited);
                continue;
            }
            if (redrawing?.Invoke(actor.ObjectIndex) == true && waited < RedrawWaitFrames)
            {
                pending[i] = (actor, frames, waited + 1);
                continue;
            }
            pending.RemoveAt(i);
            if (!game.Redraw(actor))
                warn?.Invoke($"Object {actor.ObjectIndex}: Penumbra couldn't redraw it for its new collection; it shows the change at its next redraw.");
        }
    }

    /// <summary>
    /// The record a change on the actor goes into: the identity's own, else a new one, Glamourer's with its state read now (refused when
    /// another plugin locks it, it can't be read, or Instant Pose's own look changes stand on the actor, before any change). Kept from here,
    /// so a change that throws part way still goes back.
    /// </summary>
    private (LinkRecord? Record, bool Fresh, string? Problem) Begin(LinkPlugin plugin, LookActor actor)
    {
        if (!(plugin == LinkPlugin.Glamourer ? looks.Available : profiles.Available))
            return (null, false, plugin == LinkPlugin.Glamourer ? NoGlamourer : NoCustomizePlus);
        if (switches?.Refused(plugin) is { } off)
            return (null, false, off);
        // Our stand-in following its source (the toggles reach here for any actor): a call by its index would change the real player's state.
        if (spawns.FollowsSource(actor.ObjectIndex))
            return (null, false, LinkedSpawn);
        if (game.Identity(actor) is not { } identity)
            return (null, false, $"{Name(plugin)} can't link this actor to a player, so the change couldn't be undone later. Nothing was changed.");
        if (records.FirstOrDefault(record => record.Plugin == plugin && record.Identity.Name == identity.Name) is { } held)
        {
            if (!held.Actors.Contains(actor))
                held.Actors.Add(actor);
            return (held, false, null);
        }
        string? prior = null;
        if (plugin == LinkPlugin.Glamourer)
        {
            // Glamourer may have taken Instant Pose's memory writes into the state as the game's look: put back, they would stay as yours.
            if (memoryChanged?.Invoke(actor.ObjectIndex) == true)
                return (null, false, "This actor has look changes made here. Restore them first, so Glamourer doesn't keep them.");
            var (read, state) = looks.Read(actor.ObjectIndex);
            if (read.Status == LinkStatus.Locked)
                return (null, false, "Another plugin has locked this actor's Glamourer state, so it's left alone.");
            if (read.Status != LinkStatus.Done || state == null)
                return (null, false, $"Glamourer couldn't read this actor's state ({Describe(read, "Glamourer")}), so the change couldn't be undone later. Nothing was changed.");
            prior = state;
        }
        var record = new LinkRecord(plugin, identity, ++order, prior);
        record.Actors.Add(actor);
        records.Add(record);
        return (record, true, null);
    }

    /// <summary>A record just made whose first change failed: nothing to put back.</summary>
    private void Abandon(LinkRecord record, bool fresh)
    {
        if (fresh)
            records.Remove(record);
    }

    /// <summary>
    /// Puts each record back in the order given, dropping it before its calls so it is never put back twice; <paramref name="done"/> is told each
    /// that went back. What failed.
    /// </summary>
    private List<string> PutBack(List<LinkRecord> list, Action<LinkRecord>? done = null)
    {
        var failed = new List<string>();
        foreach (var record in list)
        {
            records.Remove(record);
            try
            {
                if (Undo(record) is { } problem)
                    failed.Add(problem);
                else
                    done?.Invoke(record);
            }
            catch (Exception e)
            {
                failed.Add($"Couldn't restore {Whose(record)} {Name(record.Plugin)} state: {e.Message}");
            }
        }
        foreach (var problem in failed)
            warn?.Invoke(problem);
        return failed;
    }

    private string? Undo(LinkRecord record)
    {
        if (record.Plugin == LinkPlugin.CustomizePlus)
        {
            if (record.Temporary is not { } temporary)
                return null;
            if (!profiles.Available)
                return $"Customize+ isn't loaded or its version changed, so {Whose(record)} temporary profile wasn't removed. Temporary profiles aren't saved.";
            var removed = profiles.Remove(temporary);
            return removed.Status is LinkStatus.Done or LinkStatus.Nothing
                ? null
                : $"Customize+ couldn't remove {Whose(record)} temporary profile ({Describe(removed, "Customize+")}).";
        }
        if (!looks.Available)
            return $"Glamourer isn't loaded or its version changed, so {Whose(record)} Glamourer state wasn't restored.";
        LookActor? same = null;
        if (game.InGPose)
            foreach (var actor in record.Actors)
                if (game.Tracked(actor.ObjectIndex) == actor && game.Exists(actor))
                {
                    same = actor;
                    break;
                }
        var outcome = same is { } still ? looks.Restore(still.ObjectIndex, record.Prior!) : looks.RestoreByName(record.Identity.Name, record.Prior!);
        return outcome.Status is LinkStatus.Done or LinkStatus.Nothing
            ? null
            : $"Glamourer couldn't restore {Whose(record)} state ({Describe(outcome, "Glamourer")}).";
    }

    private static string Whose(LinkRecord record) => record.Identity.You ? "your" : record.Identity.Name + "'s";

    public static string Name(LinkPlugin plugin) => plugin switch
    {
        LinkPlugin.Penumbra => "Penumbra",
        LinkPlugin.Glamourer => "Glamourer",
        _ => "Customize+",
    };

    private static string Describe(LinkOutcome outcome, string plugin) => outcome.Status switch
    {
        LinkStatus.NotLoaded => $"{plugin} isn't loaded",
        LinkStatus.Locked => "locked by another plugin",
        LinkStatus.Missing => "it no longer exists",
        _ => $"error {outcome.Code}",
    };
}
