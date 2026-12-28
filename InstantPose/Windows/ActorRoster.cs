using Dalamud.Plugin.Services;
using InstantPose.Camera;
using InstantPose.Game;

namespace InstantPose.Windows;

/// <summary>
/// One row of the actor list: the actor, its list name (the game's unless renamed; what a .chara nickname and a camera preset's orbit take),
/// the game's name, whose it is, its spawn when ours, whether it is drawn visible (null without a draw object; off too when the game isn't
/// drawing it: off screen, out of draw range) and whether the user hid it (<see cref="ActorActions.Hidden"/>). <see cref="Shown"/> and
/// <see cref="GameShown"/> are the same two names with the Hide player names setting applied (<see cref="ShownNames"/>), for the UI only.
/// A GPose Together stand-in (<see cref="ActorKind.Together"/>) is listed under <see cref="Member"/>, the member's character name, as its
/// <see cref="Name"/>, and <see cref="Shown"/> as other players' names are. Another member's spawn made here (G4b) is
/// <see cref="ActorKind.Together"/> too, under its own list name, with <see cref="Creator"/> its maker's name as the lists show it.
/// </summary>
internal sealed record ActorRow(ActorId Id, string Name, string GameName, ActorKind Kind, SpawnView? Spawn, bool? Visible, bool Hidden, string Shown,
    string GameShown, bool Renamed, string? Member = null, string? Creator = null)
{
    public int Index => Id.ObjectIndex;

    /// <summary>Whether the list greys the name: the game isn't drawing the actor and the user didn't hide it (<see cref="ActorRules.Dimmed"/>).</summary>
    public bool Dimmed => ActorRules.Dimmed(Hidden, Visible);

    /// <summary>Why the actor can't be shown, hidden or moved yet, or null: a spawn of ours still being drawn, or no draw object.</summary>
    public string? NotReady => Spawn is { Settled: false } ? "Still spawning." : Visible == null ? "The actor isn't drawn right now." : null;
}

/// <summary>
/// The actor list's actions, shared by the Scene window's Actors group and the Bridge tool: the rows (the player's copy, our spawns, every
/// other tracked actor marked not ours), rename (the list's name only, Brio's design), hide and show, Move to you, Move to camera, clone and
/// delete (ours only), each on any row the rules allow (<see cref="ActorRules"/>); the actors from the world listed and copied in (<see cref="WorldSources"/>); the partner presets spawned, saved and
/// deleted (<see cref="PartnerPresetStore"/>, <see cref="ActorSpawns.SpawnPreset"/>); and the GPose target sync, Brio's
/// <c>Game/Core/TargetService.cs</c> (GPL-3.0) with its two settings (<c>Config/PosingConfiguration.cs</c>), run once a tick
/// (<see cref="TargetSync"/>); and the setting that hides player names in the lists, the pickers and the GPose target window
/// (<see cref="ShownNames"/>, <see cref="TargetNameHook"/>). Framework thread only.
/// </summary>
internal sealed class ActorRoster : IDisposable
{
    private readonly PoseSession session;
    private readonly PoseEditor editor;
    private readonly Configuration config;
    private readonly Action save;
    private readonly ITargetManager targets;
    private readonly IObjectTable objects;
    private readonly Func<bool> windowOpen;
    private readonly IPluginLog log;
    private readonly TargetSync sync = new();
    private readonly HookStatus tickErrors = new("GPose target sync", "framework tick");

    public ActorRoster(PoseSession session, PoseEditor editor, Configuration config, Action save, ITargetManager targets, IObjectTable objects,
        Func<bool> windowOpen, IPluginLog log)
    {
        this.session = session;
        this.editor = editor;
        this.config = config;
        this.save = save;
        this.targets = targets;
        this.objects = objects;
        this.windowOpen = windowOpen;
        this.log = log;
        editor.ActorPicked += OnPicked;
        session.Tracker.ActorRemoved += OnActorRemoved;
    }

    /// <summary>The New actor button's option, for this session: the source's drawn spot.</summary>
    public bool CopyPosition { get; set; }

    /// <summary>Whether picking an actor to pose makes it the GPose target; saved.</summary>
    public bool PickSetsTarget
    {
        get => config.PickSetsGPoseTarget;
        set
        {
            if (config.PickSetsGPoseTarget == value)
                return;
            config.PickSetsGPoseTarget = value;
            save();
        }
    }

    /// <summary>Whether a new GPose target becomes the actor to pose; saved.</summary>
    public bool TargetPicks
    {
        get => config.GPoseTargetPicks;
        set
        {
            if (config.GPoseTargetPicks == value)
                return;
            config.GPoseTargetPicks = value;
            save();
        }
    }

    /// <summary>Whether the lists, the pickers and the GPose target window show a player character as "Actor N" (<see cref="ShownNames"/>, <see cref="TargetNameHook"/>); saved.</summary>
    public bool HidePlayerNames
    {
        get => config.HidePlayerNames;
        set
        {
            if (config.HidePlayerNames == value)
                return;
            config.HidePlayerNames = value;
            save();
        }
    }

    /// <summary>
    /// The GPose Together member's character the actor at an index stands in for (<c>StandIns.MemberOf</c>), while Together runs; null
    /// otherwise. Such a row is <see cref="ActorKind.Together"/>.
    /// </summary>
    public Func<int, (string Name, uint World)?>? StandIn { get; set; }

    /// <summary>A GPose copy whose member is already listed on their appearance clone.</summary>
    public Func<int, bool>? CoveredCopy { get; set; }

    /// <summary>
    /// The name of the GPose Together member whose spawn the actor at an index is (<c>RemoteActors.CreatorAt</c>), while Together runs; null
    /// otherwise. Such a row is <see cref="ActorKind.Together"/>: never deleted nor renamed here, its look refused too.
    /// </summary>
    public Func<int, string?>? RemoteSpawn { get; set; }

    /// <summary>The GPose target when it is a tracked actor, else null.</summary>
    public int? TargetIndex => Tracked(TargetNow) ? TargetNow.ObjectIndex : null;

    /// <summary>The GPose target now as an identity; address 0 for none.</summary>
    private ActorId TargetNow => targets.GPoseTarget is { } target ? new ActorId(target.ObjectIndex, target.Address) : default;

    /// <summary>The rows in the list's order: you, our spawns, GPose Together's stand-ins, then every other tracked actor.</summary>
    public List<ActorRow> Rows()
    {
        var actors = session.Tracker.Actors;
        var views = session.Spawns.Views;
        var rows = new List<ActorRow>(actors.Count);
        var hide = config.HidePlayerNames;
        var yourCopy = session.YourCopy.Index;
        var standIn = StandIn;
        var remoteSpawn = RemoteSpawn;
        foreach (var actor in actors)
        {
            var id = new ActorId(actor.ObjectIndex, actor.Address);
            var spawn = views.FirstOrDefault(view => view.Actor.ObjectIndex == actor.ObjectIndex);
            var member = standIn?.Invoke(actor.ObjectIndex)?.Name;
            if (member != null && CoveredCopy?.Invoke(actor.ObjectIndex) == true)
                continue;
            // Another member's spawn: its maker, shown as a player's name is (hidden, they are "another member").
            var creator = member == null && remoteSpawn?.Invoke(actor.ObjectIndex) is { } maker ? hide ? "Another member" : maker : null;
            var kind = ActorRules.Kind(actor.ObjectIndex, spawn != null, yourCopy, member != null || creator != null);
            var visible = session.Actions.Visible(actor.ObjectIndex);
            var hidden = session.Actions.Hidden(actor.ObjectIndex);
            // A stand-in goes by its member's character name, hidden as any player's is; a list name from before it stood in is left unused.
            if (member != null)
            {
                rows.Add(new ActorRow(id, member, actor.Name, kind, spawn, visible, hidden, ShownNames.Game(member, hide, true, actor.ObjectIndex),
                    ShownNames.Game(actor.Name, hide, actor.IsPlayer, actor.ObjectIndex), false, member));
                continue;
            }
            var rename = session.Names.Get(id, hide);
            rows.Add(new ActorRow(id, rename ?? actor.Name, actor.Name, kind, spawn, visible,
                hidden, ShownNames.Of(rename, actor.Name, hide, actor.IsPlayer, actor.ObjectIndex), ShownNames.Game(actor.Name, hide, actor.IsPlayer, actor.ObjectIndex),
                rename != null, Creator: creator));
        }
        // By kind, then index.
        int Group(ActorRow row) => row.Kind switch { ActorKind.Yours => 0, ActorKind.Ours => 1, ActorKind.Together => 2, _ => 3 };
        return [.. rows.OrderBy(Group).ThenBy(row => row.Index)];
    }

    public ActorRow? Row(int objectIndex) => Rows().FirstOrDefault(row => row.Index == objectIndex);

    /// <summary>Why the action can't run on the actor now, or null.</summary>
    public string? Refusal(ActorRow row, ActorAction action)
    {
        if (row.Creator != null && action is ActorAction.Delete or ActorAction.Rename)
            return action == ActorAction.Delete ? ActorRules.RemoteSpawnDelete : ActorRules.RemoteSpawnRename;
        if (ActorRules.Refusal(row.Kind, action) is { } refused)
            return refused;
        if (action == ActorAction.Redraw && (row.Hidden ? "Show the actor first." : session.Appearances.Redrawing(row.Index) != null ? ActorAppearances.AlreadyRedrawing : null) is { } busy)
            return busy;
        return action is ActorAction.Hide or ActorAction.MoveToYou or ActorAction.MoveToCamera or ActorAction.Clone or ActorAction.Redraw ? row.NotReady : null;
    }

    /// <summary>The list's name for the actor; empty goes back to the game's. The game object keeps its name. Why not, or null.</summary>
    public string? Rename(int objectIndex, string? name)
    {
        if (Find(objectIndex, ActorAction.Rename, out var row) is { } problem)
            return problem;
        session.Names.Set(row!.Id, name);
        return null;
    }

    /// <summary>Hides or shows the actor with its weapons and ornament (<see cref="ActorActions.SetVisible"/>). Why not, or null.</summary>
    public string? SetVisible(int objectIndex, bool visible) =>
        Find(objectIndex, ActorAction.Hide, out _) ?? session.Actions.SetVisible(objectIndex, visible);

    /// <summary>Loads the actor's body again (<see cref="ActorAppearances.Redraw"/>); its place and pose are kept (<see cref="RedrawHold"/>). Why not, or null.</summary>
    public string? Redraw(int objectIndex) => Find(objectIndex, ActorAction.Redraw, out _) ?? session.Appearances.Redraw(objectIndex);

    /// <summary>Redraws every picked actor, or the posed one when none is picked (the hotkey): how many, and the first problem.</summary>
    public (int Done, string? Problem) RedrawPicked()
    {
        int[] actors = session.Picks.Count > 0 ? [.. session.Picks.Picked.Select(picked => picked.ObjectIndex)] : editor.Actor is { } posed ? [posed.ObjectIndex] : [];
        if (actors.Length == 0)
            return (0, "Pick an actor first.");
        var done = 0;
        string? first = null;
        foreach (var index in actors)
        {
            if (Redraw(index) is { } problem)
                first ??= problem;
            else
                done++;
        }
        return (done, first);
    }

    /// <summary>
    /// Puts the actor at your drawn spot, facing your way (<see cref="ActorActions.MoveToYou"/>). An override of Instant Pose's on it moves
    /// there too, as one undo step, so it doesn't hold the actor where it was. An import's preview is ended first (kept as its own undo step),
    /// before the override is looked at and the game written (a cancel's restore would undo the move); refused while an edit is under way. Why not, or null.
    /// </summary>
    public string? MoveToYou(int objectIndex)
    {
        if (Find(objectIndex, ActorAction.MoveToYou, out _) is { } problem)
            return problem;
        if (editor.ModelYield() is { } blocked)
            return blocked;
        if (session.Actions.MoveToYou(objectIndex, out var why) is not { } placed)
            return why;
        editor.ModelPlace(objectIndex, placed.Spot, placed.Turn, "Move to you");
        return null;
    }

    /// <summary>
    /// Moves the actor under the GPose camera through its model transform, one undo step as an Actor-section edit (Brio's design): the
    /// camera's X and Z, the actor's own height kept (<see cref="ActorRules.UnderCamera"/>), its turn and scale kept. Why not, or null.
    /// </summary>
    public string? MoveToCamera(int objectIndex)
    {
        if (Find(objectIndex, ActorAction.MoveToCamera, out _) is { } problem)
            return problem;
        if (GameCamera.Read() is not { } camera || GameCamera.Position(camera.View) is not { } eye)
            return "Couldn't read the camera.";
        return editor.ModelMove(objectIndex, now => now with { Position = ActorRules.UnderCamera(now.Position, eye) }, "Move to camera");
    }

    /// <summary>How many actors Bring here would move: the picked rows, else the posed actor, else none.</summary>
    public int BringCount => session.Picks.Count > 0 ? session.Picks.Count : editor.Actor != null ? 1 : 0;

    /// <summary>
    /// Brings the picked actors (in the order they were picked), or the posed actor when none is picked, in front of the free camera at
    /// <paramref name="camera"/>: a row facing it, each at its own height, its scale kept (<see cref="ActorRules.InFrontOfCamera"/>). Each
    /// actor's move is its own undo step on that actor, as Move to camera's; an actor refused keeps its place on the row empty. How many moved,
    /// and the first problem.
    /// </summary>
    public (int Done, string? Problem) BringToCamera(FreePose camera)
    {
        int[] targets = session.Picks.Count > 0 ? [.. session.Picks.Picked.Select(picked => picked.ObjectIndex)]
            : editor.Actor != null ? [editor.ActorIndex] : [];
        var done = 0;
        string? first = null;
        for (var i = 0; i < targets.Length; i++)
        {
            var slot = i;
            var problem = Find(targets[i], ActorAction.MoveToCamera, out _) ?? editor.ModelMove(targets[i], now =>
            {
                var (spot, turn) = ActorRules.InFrontOfCamera(camera, slot, targets.Length, now.Position.Y);
                return now with { Position = spot, Rotation = turn };
            }, "Bring here");
            if (problem == null)
                done++;
            first ??= problem;
        }
        return (done, first);
    }

    /// <summary>Clones the actor (any tracked one can be the source). The spawn isn't picked and doesn't become the GPose target.</summary>
    public (SpawnView? Spawned, string? Problem) Clone(int objectIndex, bool copyPosition)
    {
        if (Find(objectIndex, ActorAction.Clone, out _) is { } problem)
            return (null, problem);
        return session.Spawns.Clone(objectIndex, copyPosition);
    }

    /// <summary>
    /// The actors from the world a spawn can copy now, our own spawns left out, whose name or kind holds <paramref name="search"/>, nearest
    /// first; none outside GPose. With <paramref name="shownNames"/> (the window's list), each name is the one shown
    /// (<see cref="ShownNames.World"/>), so a search never finds a hidden player by its name.
    /// </summary>
    public List<WorldActor> WorldActors(string? search = null, bool shownNames = false)
    {
        if (!session.GPose.IsGPosing)
            return [];
        var actors = session.Spawner.WorldActors().Where(actor => !session.Spawns.Owns(actor.ObjectIndex));
        if (shownNames)
        {
            var hide = config.HidePlayerNames;
            actors = actors.Select(actor => actor with { Name = ShownNames.World(actor.Name, actor.Kind, actor.ObjectIndex, hide) });
        }
        return WorldSources.Shown(actors, search);
    }

    /// <summary>
    /// Copies the actor from the world at the index into GPose (<see cref="ActorSpawns.AddWorld"/>), while the index still holds
    /// <paramref name="address"/> (0: whatever it holds now). The spawn isn't picked and doesn't become the GPose target.
    /// </summary>
    public (SpawnView? Spawned, string? Problem) AddFromWorld(int objectIndex, nint address, bool? copyLook = null) =>
        session.Spawns.AddWorld(objectIndex, address, copyLook);

    /// <summary>Deletes one of our spawns; any other actor, and a GPose Together stand-in, is refused. Why not, or null.</summary>
    public string? Delete(int objectIndex) => Find(objectIndex, ActorAction.Delete, out _) ?? session.Spawns.Delete(objectIndex);

    /// <summary>
    /// Why a delete of the actor at the index is refused for standing in for a GPose Together member, or null; tracked yet or not (a fresh clone
    /// has no row).
    /// </summary>
    public string? StandInRefusal(int objectIndex) =>
        StandIn?.Invoke(objectIndex) != null ? ActorRules.StandInDelete : RemoteSpawn?.Invoke(objectIndex) != null ? ActorRules.RemoteSpawnDelete : null;

    /// <summary>How many actors <see cref="DeleteAll"/> would delete: our spawns, GPose Together's stand-ins and other members' spawns left out.</summary>
    public int Deletable => session.Spawns.Views.Count(view => StandInRefusal(view.Actor.ObjectIndex) == null);

    /// <summary>Deletes every spawn of ours, newest first, but for GPose Together's stand-ins and other members' spawns. How many went.</summary>
    public int DeleteAll()
    {
        var done = 0;
        foreach (var view in session.Spawns.Views.Reverse())
            if (StandInRefusal(view.Actor.ObjectIndex) == null && session.Spawns.Delete(view.Actor.ObjectIndex) == null)
                done++;
        return done;
    }

    /// <summary>Spawns the preset with the New actor's options. The spawn isn't picked and doesn't become the GPose target.</summary>
    public (SpawnView? Spawned, string? Problem) SpawnPreset(Guid id) =>
        session.Presets.Find(id) is { } preset ? session.Spawns.SpawnPreset(preset, CopyPosition) : (null, "That preset is gone.");

    /// <summary>
    /// Keeps the preset (a new one or an edit of one by its id), saved with <paramref name="persist"/>, else in the Bridge tool's unsaved copy.
    /// Its live spawn keeps the look it spawned with. Why not, or null.
    /// </summary>
    public string? SavePreset(PartnerPreset preset, bool persist = true) =>
        session.Presets.Save(preset, session.Spawner.PlayerName, out var error, persist) ? null : error;

    /// <summary>
    /// Deletes the preset, its live spawn first (Instant Edit's <c>PartnerService.Delete</c>). An unsaved delete of a saved preset (a Bridge
    /// test's) leaves its spawn, which the release wouldn't bring back; so does a spawn mapped to a GPose Together member, which stands in. False
    /// when there was no such preset.
    /// </summary>
    public bool DeletePreset(Guid id, bool persist = true)
    {
        if (session.Presets.Find(id) == null)
            return false;
        if ((persist || session.Presets.SavedPreset(id) == null) && session.Spawns.PresetSpawn(id) is { } spawned && StandInRefusal(spawned.Actor.ObjectIndex) == null)
            session.Spawns.Delete(spawned.Actor.ObjectIndex);
        return session.Presets.Delete(id, persist);
    }

    /// <summary>Adds Instant Edit's partner presets whose Id and name are free here, and saves them (<see cref="PartnerPresetStore.Import"/>).</summary>
    public (int Imported, IReadOnlyList<string> Skipped, string? Problem) ImportFromInstantEdit() =>
        session.Presets.InstantEditPath is { } file
            ? session.Presets.Import(file, session.Spawner.PlayerName)
            : (0, [], "Couldn't find Instant Edit's settings folder.");

    /// <summary>Clones every picked actor with the New actor's options: how many, and the first problem.</summary>
    public (int Done, string? Problem) ClonePicked()
    {
        var done = 0;
        string? first = null;
        foreach (var picked in session.Picks.Picked.ToArray())
        {
            var (spawned, problem) = Clone(picked.ObjectIndex, CopyPosition);
            if (spawned != null)
                done++;
            first ??= problem;
        }
        return (done, first);
    }

    /// <summary>Deletes every picked actor that is ours; the others are left alone. How many went, and how many were skipped.</summary>
    public (int Done, int Skipped) DeletePicked()
    {
        int done = 0, skipped = 0;
        foreach (var picked in session.Picks.Picked.ToArray())
        {
            if (Delete(picked.ObjectIndex) == null)
                done++;
            else
                skipped++;
        }
        return (done, skipped);
    }

    /// <summary>How many of the picked rows are ours, which Delete picked would delete: GPose Together's stand-ins and other members' spawns left out.</summary>
    public int PickedOurs => session.Picks.Picked.Count(picked => session.Spawns.Owns(picked.ObjectIndex) && StandInRefusal(picked.ObjectIndex) == null);

    /// <summary>A click on a row: a plain one makes the actor the one to pose (a pick, which the GPose target may follow); Ctrl or Shift only picks rows for the bulk clone and delete. Why not, or null.</summary>
    public string? Click(ActorRow row, bool ctrl, bool shift, IReadOnlyList<ActorRow> shown)
    {
        session.Picks.Click(row.Id, ctrl, shift, [.. shown.Select(other => other.Id)]);
        if (ctrl || shift)
            return null;
        return editor.PickActor(row.Index) ? null
            : editor.Theirs(row.Index) ? "A GPose Together member poses this actor; it can't be posed here."
            : "Finish the current edit first.";
    }

    /// <summary>Each framework tick, after the session's: the GPose target and the posed actor kept together as the two settings say.</summary>
    public void Tick(IFramework _)
    {
        try
        {
            if (!session.GPose.IsGPosing)
            {
                sync.Reset();
                return;
            }
            sync.Step(TargetNow, config.PickSetsGPoseTarget, config.GPoseTargetPicks, Tracked, SetTarget, Pick);
        }
        catch (Exception error)
        {
            tickErrors.Fail(error, log);
        }
    }

    private void OnPicked(int objectIndex)
    {
        if (session.Tracker.Find(objectIndex) is { } actor)
            sync.Picked(new ActorId(objectIndex, actor.Address));
    }

    private void OnActorRemoved(int objectIndex) => sync.ActorGone(objectIndex);

    private bool Tracked(ActorId id) => id.Address != 0 && session.Tracker.FindAddress(id.Address)?.ObjectIndex == id.ObjectIndex;

    /// <summary>Makes the actor the GPose target; the target the game has after, which is the old one when the set didn't take.</summary>
    private ActorId SetTarget(ActorId id)
    {
        if (Tracked(id) && objects[id.ObjectIndex] is { } gameObject && gameObject.Address == id.Address)
            targets.GPoseTarget = gameObject;
        return TargetNow;
    }

    private bool Pick(ActorId id)
    {
        if (!Tracked(id) || !editor.SelectActor(id.ObjectIndex))
            return false;
        // With the window closed nothing needs the editor's watches on the new actor's bones.
        if (!windowOpen())
            editor.Release();
        return true;
    }

    /// <summary>The row at the index, and why the action can't run on it, or null.</summary>
    private string? Find(int objectIndex, ActorAction action, out ActorRow? row)
    {
        row = Row(objectIndex);
        if (row == null)
            return "The actor is gone.";
        return Refusal(row, action);
    }

    public void Dispose()
    {
        editor.ActorPicked -= OnPicked;
        session.Tracker.ActorRemoved -= OnActorRemoved;
    }
}
