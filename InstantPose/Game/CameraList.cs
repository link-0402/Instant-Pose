using System.Numerics;

namespace InstantPose.Game;

/// <summary>
/// A camera's kind (row 99 of the adoption plan). Brio's fourth kind, the cutscene camera, isn't one here: an .xcp plays over the current camera
/// (<see cref="CutscenePlayer"/>, P5.6), and the list is refused while it plays.
/// </summary>
internal enum CameraKind
{
    /// <summary>The game's own camera, nothing set: always first, never deleted, renamed or locked; an edit on it makes a new camera.</summary>
    Default,

    /// <summary>The game camera with saved values: the setup and the view.</summary>
    Game,

    /// <summary>A free camera (row 100): its own pose, speed, Move2D and movement switch, with the view's FoV offset and roll and the setup's portrait.</summary>
    Free,
}

/// <summary>One camera of the list: its id (never used again in this plugin's life), name, kind, lock, and the values a switch writes.</summary>
internal sealed class VirtualCamera(int id, CameraKind kind, string name)
{
    public int Id { get; } = id;

    public CameraKind Kind { get; } = kind;

    public string Name { get; set; } = name;

    /// <summary>A locked camera ignores edits, and leaving it keeps its saved values rather than the view shown.</summary>
    public bool Locked { get; set; }

    public CameraSetup Setup { get; set; }

    public CameraView View { get; set; }

    /// <summary>Follow's offset when the camera was left (<see cref="CameraControl.TrackRest"/>), so its framing comes back with it; null for none.</summary>
    public Vector3? TrackRest { get; set; }

    /// <summary>A free camera's pose, speed, Move2D and movement switch; unused for the other kinds.</summary>
    public FreeState Free { get; set; }
}

/// <summary>
/// The camera list (rows 98 and 99), Brio's model (<c>Game/Camera/VirtualCameraManager.cs</c>, <c>VirtualCamera.cs</c>, GPL-3.0): one game
/// camera and several saved cameras, each holding a <see cref="CameraSetup"/> and a <see cref="CameraView"/>. A switch saves the camera left
/// (unless it is locked) from the game camera and writes the next one through <see cref="CameraControl.Load"/>, so every write is touched in the
/// baseline and nothing of the camera before is left (Brio's leak at <c>VirtualCamera.cs</c> line 108 kept its widened limits). The default
/// camera is the game's own: switching to it is <see cref="CameraControl.ToDefault"/>, and an edit on it makes a camera from the view first.
/// A free camera (Brio's <c>CameraType.Free</c>, the hybrid of p5-map section 4) is a camera of the list with its own saved pose: a switch to
/// it flies the game camera (<see cref="CameraControl.Fly"/>), a switch away saves its pose and lands it, and <see cref="Leave"/> (Escape) goes
/// back to the last camera that wasn't free. Create, clone, select, delete, rename, lock and cycle (Ktisis's <c>CameraManager.SetNext</c> and
/// <c>SetPrevious</c>, wrapping round). Kept for one GPose session; a camera is saved as a <see cref="CameraRecord"/> (<see cref="RecordCurrent"/>)
/// and a record loaded as a new camera (<see cref="Load"/>), for the presets and P8's scenes. Every edit through <see cref="Edit"/> is recorded
/// in the camera's own undo history (<see cref="History"/>, apart from the pose's): a gesture opens on the first change with the camera's values
/// then, takes its values again after each change, and is one step once <see cref="Commit"/> ends it (the Camera tab once no widget is held, the
/// Bridge after each call, a switch or an undo before theirs). <see cref="Undo"/> and <see cref="Redo"/> set only the fields the step changed,
/// through the control's setters, so the game's own turns and a free camera's flight since stay; a camera switch, create, delete, rename, lock,
/// a preset load and the free camera's flight are not steps. No game access: the offline tests compile this file. Framework thread only.
/// </summary>
internal sealed class CameraList
{
    public const int MaxName = 32;
    public const string DefaultName = "Default";
    public const string DefaultHint = "The default camera is the game's own: a change makes a new camera from the view.";
    public const string LockedRefused = "The camera is locked: unlock it to change it.";
    public const string NoCamera = "There is no such camera.";
    public const string FlyingRefused = "A free camera hides the game camera's view that Add camera copies: leave the free camera first, or add a free camera.";
    public const string NoAnchor = "The preset is placed by the GPose target or your GPose character, and neither is there.";

    private readonly CameraControl control;
    private readonly List<VirtualCamera> cameras = [];
    private int nextId = 1;
    // The last current camera that wasn't free: where Leave goes.
    private int ground;
    // The gesture open on a camera: its values before the first change and after the last.
    private (int Camera, CameraSaved Before, CameraSaved After)? open;

    /// <param name="control">The game camera's control every switch and edit goes through.</param>
    /// <param name="undoLimit">The undo steps kept per camera (the setting); <see cref="CameraHistory.DefaultLimit"/> without it.</param>
    public CameraList(CameraControl control, Func<int>? undoLimit = null)
    {
        this.control = control;
        History = new CameraHistory(undoLimit ?? (() => CameraHistory.DefaultLimit));
        cameras.Add(new VirtualCamera(0, CameraKind.Default, DefaultName));
        Current = cameras[0];
    }

    /// <summary>The cameras' undo steps, per camera.</summary>
    public CameraHistory History { get; }

    /// <summary>Whether the current camera has a step to undo now (a gesture still open that changed something counts).</summary>
    public bool CanUndo => EditRefusal == null && (History.UndoCount(Current.Id) > 0 ||
                                                   open is { } gesture && gesture.Camera == Current.Id && !CameraSaved.Same(Current.Kind, gesture.Before, gesture.After));

    /// <summary>Whether the current camera has a step to redo now.</summary>
    public bool CanRedo => EditRefusal == null && History.RedoCount(Current.Id) > 0;

    /// <summary>The cameras, the default first, then in the order made.</summary>
    public IReadOnlyList<VirtualCamera> Cameras => cameras;

    public VirtualCamera Current { get; private set; }

    /// <summary>The last orbit target that went, with the cameras it was taken from; null until one goes, and after a switch or <see cref="Clear"/>.</summary>
    public string? Note { get; private set; }

    /// <summary>Why the current camera can't be edited now (locked), or null.</summary>
    public string? EditRefusal => Current.Locked ? LockedRefused : null;

    public VirtualCamera? Find(int id) => cameras.FirstOrDefault(camera => camera.Id == id);

    /// <summary>
    /// The saved values of <paramref name="camera"/>: for the current one, unless locked, the game camera's now (its setup and view), as a
    /// switch would save them. Null when the current one's can't be read.
    /// </summary>
    public (CameraSetup Setup, CameraView View)? Saved(VirtualCamera camera) =>
        camera != Current || camera.Locked ? (camera.Setup, camera.View) : control.View is { } view ? (control.Setup, view) : null;

    /// <summary>A free camera's saved pose, speed and switches: for the current one, unless locked, the flight's now.</summary>
    public FreeState SavedFree(VirtualCamera camera) =>
        camera == Current && !camera.Locked && camera.Kind == CameraKind.Free && control.Flight is { } flight ? flight.State : camera.Free;

    /// <summary>
    /// An edit of the current camera through the control; refused on a locked one. On the default camera, which holds nothing, an edit first
    /// makes a camera from the view (<see cref="Create"/>) and makes it current, so the edit lands there (P5.2's flow: change a property, no Add
    /// first); an edit it refuses takes that camera back again, with no write. A <paramref name="reset"/> on the default camera does nothing:
    /// it is as GPose began already. The change is part of the gesture open on the camera (<see cref="Commit"/>); on the default camera the
    /// gesture opens on the camera made, from the view it took. Why not, or null.
    /// </summary>
    public string? Edit(Func<CameraControl, string?> change, bool reset = false)
    {
        if (EditRefusal is { } refused)
            return refused;
        if (Current.Kind != CameraKind.Default)
            return Change(change);
        if (reset)
            return null;
        if (Create() is { } why)
            return why;
        var made = Current;
        if (Change(change) is not { } failed)
            return null;
        // The new camera holds the default's view and nothing set: dropping it leaves the game camera as it is.
        open = null;
        cameras.Remove(made);
        Current = cameras[0];
        return failed;
    }

    /// <summary>
    /// Ends the gesture open on a camera: one undo step from its values before the first change to its values after the last, when they differ
    /// (the redo steps go). Nothing when no gesture is open.
    /// </summary>
    public void Commit()
    {
        if (open is not { } gesture)
            return;
        open = null;
        if (Find(gesture.Camera) is { } camera && !CameraSaved.Same(camera.Kind, gesture.Before, gesture.After))
            History.Push(gesture.Camera, new CameraStep(gesture.Before, gesture.After));
    }

    /// <summary>The current camera back as it was before its last step (the gesture open ended first). Refused on a locked camera. Why not, or null.</summary>
    public string? Undo() => Step(true);

    /// <summary>The current camera's last undone step made again. Why not, or null.</summary>
    public string? Redo() => Step(false);

    /// <summary>
    /// The current camera's record (<see cref="CameraRecords.From"/>) named <paramref name="name"/>: its values as shown (a locked camera's saved
    /// ones; the default camera's view as a game camera with nothing set), the orbit target and the tracked bones' actor as <paramref name="link"/>
    /// names them (tracking whose actor it can't name is left out), positions relative to <paramref name="spot"/> by <paramref name="anchor"/>.
    /// Null when the camera can't be read.
    /// </summary>
    public CameraRecord? RecordCurrent(string name, Func<ActorId, CameraOrbitLink?> link, CameraAnchor anchor, Vector3 spot) =>
        Snap(Current) is { } now
            ? CameraRecords.From(Current.Kind, name, now.Setup, now.View, now.Free, now.Setup.Orbit is { } orbit ? link(orbit) : null, anchor, spot,
                now.Setup.Track is { } track && link(track.Actor) is { } who ? new CameraTrackLink(track.Mode, who, track.Bones) : null)
            : null;

    /// <summary>
    /// A new camera from <paramref name="record"/>, named after it, placed by <paramref name="spot"/> (the anchor's position now;
    /// <see cref="CameraRecords.Place"/>), orbiting <paramref name="orbit"/> and tracking the record's bones of <paramref name="track"/> (a game
    /// camera), made current: a switch, the camera left saved first; a free camera flies. Not an undo step. Why not, or null.
    /// </summary>
    public string? Load(CameraRecord record, Vector3? spot, ActorId? orbit, ActorId? track = null)
    {
        var game = record.Kind != CameraKind.Free;
        if (CameraRecords.Place(record, spot, game ? orbit : null, game ? track : null) is not { } placed)
            return NoAnchor;
        if (control.Problem is { } why)
            return why;
        return record.Kind == CameraKind.Free
            ? Add(CameraKind.Free, new CameraSetup { Portrait = placed.Setup.Portrait }, placed.View, placed.Free with { Speed = FreeCameraMotion.ClampSpeed(placed.Free.Speed) }, record.Name)
            : Add(CameraKind.Game, placed.Setup, placed.View, default, record.Name);
    }

    /// <summary>
    /// The change through the control, in the gesture open on the current camera (one opened from its values now when none is): the camera read
    /// just before and after it, and only what it moved folded into the gesture (<see cref="CameraSaved.Fold"/>).
    /// </summary>
    private string? Change(Func<CameraControl, string?> change)
    {
        if (open is { } other && other.Camera != Current.Id)
            Commit();
        var before = Snap(Current);
        if (open == null && before is { } start)
            open = (Current.Id, start, start);
        var why = change(control);
        if (open is { } gesture && before is { } changeBefore && Snap(Current) is { } changeAfter)
        {
            var (from, to) = CameraSaved.Fold(gesture.Before, gesture.After, changeBefore, changeAfter);
            open = (gesture.Camera, from, to);
        }
        return why;
    }

    /// <summary>A camera's values as a step holds them (<see cref="Saved"/> and <see cref="SavedFree"/>); null when the current one's can't be read.</summary>
    private CameraSaved? Snap(VirtualCamera camera) => Saved(camera) is { } saved ? new CameraSaved(saved.Setup, saved.View, SavedFree(camera)) : null;

    private string? Step(bool undo)
    {
        if (EditRefusal is { } refused)
            return refused;
        Commit();
        if (Current.Kind != CameraKind.Default && control.Problem is { } why)
            return why;
        return undo ? History.Undo(Current.Id, step => Put(step.After, step.Before)) : History.Redo(Current.Id, step => Put(step.Before, step.After));
    }

    /// <summary>
    /// The fields <paramref name="from"/> and <paramref name="to"/> differ in set to <paramref name="to"/>'s through the control's setters, the
    /// limits and portrait first, as P5.2's setters take them; every other field stays as it is now. A free camera's free state, FoV offset, roll
    /// and portrait only. Not a step itself. The first refusal, or null.
    /// </summary>
    private string? Put(CameraSaved from, CameraSaved to)
    {
        string? first = null;
        void Set(bool differs, Func<string?> set)
        {
            if (differs && set() is { } why)
                first ??= why;
        }
        if (Current.Kind == CameraKind.Free)
        {
            Set(from.Free.Pose != to.Free.Pose, () => control.SetFreePose(to.Free.Pose));
            Set(from.Free.Speed != to.Free.Speed, () => control.SetFreeSpeed(to.Free.Speed));
            Set(from.Free.Move2D != to.Free.Move2D, () => control.SetMove2D(to.Free.Move2D));
            Set(from.Free.Moves != to.Free.Moves, () => control.SetFreeMoves(to.Free.Moves));
            Set(from.Setup.Portrait != to.Setup.Portrait, () => control.SetPortrait(to.Setup.Portrait));
            Set(from.View.Zoom != to.View.Zoom, () => control.SetZoom(to.View.Zoom));
            Set(from.View.Roll != to.View.Roll, () => control.SetRoll(to.View.Roll));
            return first;
        }
        Set(from.Setup.DelimitDistance != to.Setup.DelimitDistance, () => control.SetDelimitDistance(to.Setup.DelimitDistance));
        Set(from.Setup.DelimitPitch != to.Setup.DelimitPitch, () => control.SetDelimitPitch(to.Setup.DelimitPitch));
        Set(from.Setup.Portrait != to.Setup.Portrait, () => control.SetPortrait(to.Setup.Portrait));
        Set(from.View.Angle != to.View.Angle, () => control.SetAngle(to.View.Angle));
        Set(from.View.Pan != to.View.Pan, () => control.SetPan(to.View.Pan));
        Set(from.View.Distance != to.View.Distance, () => control.SetDistance(to.View.Distance));
        Set(from.View.Zoom != to.View.Zoom, () => control.SetZoom(to.View.Zoom));
        Set(from.View.Roll != to.View.Roll, () => control.SetRoll(to.View.Roll));
        Set(from.Setup.Offset != to.Setup.Offset, () => control.SetOffset(to.Setup.Offset));
        Set(from.Setup.Fixed != to.Setup.Fixed, () => control.SetFixed(to.Setup.Fixed));
        Set(from.Setup.NoCollision != to.Setup.NoCollision, () => control.SetCollision(!to.Setup.NoCollision));
        Set(from.Setup.Orbit != to.Setup.Orbit, () => control.SetOrbit(to.Setup.Orbit));
        Set(from.Setup.Track != to.Setup.Track, () => control.SetTracking(to.Setup.Track));
        Set(from.Setup.Ortho != to.Setup.Ortho || from.Setup.OrthoHeight != to.Setup.OrthoHeight, () => control.SetOrtho(to.Setup.Ortho, to.Setup.OrthoHeight));
        return first;
    }

    /// <summary>A new camera from the view now (angles, pan, distance, FoV offset, roll and portrait), nothing else set, made current.</summary>
    public string? Create()
    {
        if (control.Problem is { } why)
            return why;
        if (control.Flight != null)
            return FlyingRefused;
        if (control.View is not { } view)
            return CameraControl.Unreadable;
        // Locked or the default, the view shown is what the new one starts from.
        return Add(CameraKind.Game, new CameraSetup { Portrait = control.Setup.Portrait }, view, default, null);
    }

    /// <summary>
    /// A new free camera from the view now: at the view's eye, looking where it looks (<see cref="CameraControl.ViewPose"/>), with the view's FoV
    /// offset, roll and portrait, at <paramref name="speed"/> metres a second, the keys moving it when <paramref name="moves"/>; made current, so it
    /// flies.
    /// </summary>
    public string? CreateFree(float speed, bool moves)
    {
        if (control.Problem is { } why)
            return why;
        if (control.View is not { } view || control.ViewPose is not { } pose)
            return CameraControl.Unreadable;
        return Add(CameraKind.Free, new CameraSetup { Portrait = control.Setup.Portrait }, view,
            new FreeState(pose, FreeCameraMotion.ClampSpeed(speed), false, moves), null);
    }

    /// <summary>A copy of a camera's saved values (the current one's as shown, unless it is locked), unlocked, made current.</summary>
    public string? Clone(int id)
    {
        if (Find(id) is not { } source)
            return NoCamera;
        if (source.Kind == CameraKind.Default)
            return "The default camera holds nothing to copy: Add makes a camera from the view.";
        if (control.Problem is { } why)
            return why;
        if (Saved(source) is not { } saved)
            return CameraControl.Unreadable;
        var rest = source == Current && !source.Locked ? control.TrackRest : source.TrackRest;
        return Add(source.Kind, saved.Setup, saved.View, SavedFree(source), $"{source.Name} copy", rest);
    }

    /// <summary>
    /// Makes a camera current: the camera left saved from the game camera (unless locked; the default saves nothing; a free camera its flight
    /// too; Follow's offset with it), then the next one written (with its own Follow offset) or flown, or everything put back for the default.
    /// Nothing changes when the switch is refused. A gesture open ends first.
    /// </summary>
    public string? Select(int id)
    {
        Commit();
        if (Find(id) is not { } target)
            return NoCamera;
        if (target == Current)
            return null;
        if (control.Problem is { } why)
            return why;
        if (Current.Kind != CameraKind.Default && !Current.Locked)
        {
            if (control.View is not { } view)
                return CameraControl.Unreadable;
            if (Current.Kind == CameraKind.Free && control.Flight is { } flight)
                Current.Free = flight.State;
            Current.Setup = control.Setup;
            Current.View = view;
            Current.TrackRest = control.TrackRest;
        }
        var refused = target.Kind switch
        {
            CameraKind.Default => control.ToDefault(),
            CameraKind.Free => control.Fly(target.Setup, target.View, target.Free, target.Locked),
            _ => control.Load(target.Setup, target.View, target.TrackRest),
        };
        if (refused != null)
            return refused;
        if (Current.Kind != CameraKind.Free)
            ground = Current.Id;
        Current = target;
        // An orbit target that went belongs to the camera left.
        Note = null;
        return null;
    }

    /// <summary>Leaves the free camera for the last current camera that wasn't free (the default when it went). Nothing on another camera.</summary>
    public string? Leave() => Current.Kind != CameraKind.Free ? null : Select(Find(ground) is { Kind: not CameraKind.Free } back ? back.Id : 0);

    /// <summary>The next camera (<paramref name="step"/> 1) or the one before (-1), round the list's ends.</summary>
    public string? Cycle(int step)
    {
        var at = cameras.IndexOf(Current);
        var next = ((at + step) % cameras.Count + cameras.Count) % cameras.Count;
        return Select(cameras[next].Id);
    }

    /// <summary>Deletes a camera with its undo steps; the current one hands over to the default camera first. The default camera stays.</summary>
    public string? Delete(int id)
    {
        if (Find(id) is not { } camera)
            return NoCamera;
        if (camera.Kind == CameraKind.Default)
            return "The default camera can't be deleted.";
        if (camera == Current && Select(0) is { } why)
            return why;
        Commit();
        cameras.Remove(camera);
        History.Forget(camera.Id);
        return null;
    }

    /// <summary>
    /// Deletes every camera but the default, with their undo steps (a scene load's Replace, p8-map decision 2: only what Instant Pose made): the
    /// default camera made current first, so nothing of the ones deleted stays on the game camera. Refused, nothing deleted, when that switch is.
    /// How many, and why not.
    /// </summary>
    public (int Deleted, string? Problem) DeleteAll()
    {
        if (Select(0) is { } why)
            return (0, why);
        var made = cameras.Where(camera => camera.Kind != CameraKind.Default).ToList();
        foreach (var camera in made)
        {
            cameras.Remove(camera);
            History.Forget(camera.Id);
        }
        ground = 0;
        return (made.Count, null);
    }

    /// <summary>The camera's name, trimmed, at most <see cref="MaxName"/> characters; empty gives "Camera N" (or "Free camera N") back.</summary>
    public string? Rename(int id, string? name)
    {
        if (Find(id) is not { } camera)
            return NoCamera;
        if (camera.Kind == CameraKind.Default)
            return "The default camera keeps its name.";
        var text = (name ?? string.Empty).Trim();
        camera.Name = text.Length == 0 ? $"{(camera.Kind == CameraKind.Free ? "Free camera" : "Camera")} {camera.Id}" : text.Length > MaxName ? text[..MaxName] : text;
        return null;
    }

    /// <summary>Locks or unlocks a camera. Locking the current one saves the view shown, which it then keeps.</summary>
    public string? SetLocked(int id, bool locked)
    {
        if (Find(id) is not { } camera)
            return NoCamera;
        if (camera.Kind == CameraKind.Default)
            return "The default camera is the game's own: there is nothing to lock.";
        if (locked == camera.Locked)
            return null;
        if (locked && camera == Current)
        {
            if (control.Problem is { } why)
                return why;
            if (control.View is not { } view)
                return CameraControl.Unreadable;
            if (camera.Kind == CameraKind.Free && control.Flight is { } flight)
                camera.Free = flight.State;
            camera.Setup = control.Setup;
            camera.View = view;
            camera.TrackRest = control.TrackRest;
        }
        camera.Locked = locked;
        // A locked free camera neither moves nor turns.
        if (camera == Current && control.Flight is { } flying)
            flying.Locked = locked;
        return null;
    }

    /// <summary>
    /// An orbit target or tracked actor went: every camera orbiting the actor at <paramref name="objectIndex"/> (and at <paramref name="address"/>,
    /// when given) orbits the game's target again, and every camera tracking its bones stops, the current one at once, with a note naming them.
    /// How many cameras lost their target or tracking; 0 the second time.
    /// </summary>
    public int OrbitGone(int objectIndex, nint address = 0)
    {
        bool Matches(ActorId? orbit) => orbit is { } actor && actor.ObjectIndex == objectIndex && (address == 0 || actor.Address == address);
        var names = new List<string>();
        var tracking = new List<string>();
        var changed = 0;
        foreach (var camera in cameras)
        {
            var setup = camera == Current ? control.Setup : camera.Setup;
            var orbits = Matches(setup.Orbit);
            var tracks = Matches(setup.Track?.Actor);
            if (camera == Current && orbits)
                control.SetOrbit(null);
            if (camera == Current && tracks)
                control.SetTracking(null);
            // The saved value too: a locked current camera hands it back on the next switch.
            camera.Setup = camera.Setup with
            {
                Orbit = Matches(camera.Setup.Orbit) ? null : camera.Setup.Orbit,
                Track = Matches(camera.Setup.Track?.Actor) ? null : camera.Setup.Track,
            };
            if (orbits)
                names.Add(camera.Name);
            if (tracks)
                tracking.Add(camera.Name);
            if (orbits || tracks)
                changed++;
        }
        var parts = new List<string>();
        if (names.Count > 0)
            parts.Add($"{string.Join(", ", names)} {(names.Count == 1 ? "orbits" : "orbit")} the game's target again");
        if (tracking.Count > 0)
            parts.Add($"{string.Join(", ", tracking)} {(tracking.Count == 1 ? "tracks" : "track")} no bones");
        if (parts.Count > 0)
            Note = $"Actor {objectIndex} is gone: {string.Join("; ", parts)}.";
        // Its slot is handed out again at the same address: no undo step, nor the gesture open, brings it back.
        History.DropOrbit(Matches);
        if (open is { } gesture)
            open = gesture with { Before = CameraHistory.WithoutOrbit(gesture.Before, Matches), After = CameraHistory.WithoutOrbit(gesture.After, Matches) };
        return changed;
    }

    /// <summary>
    /// GPose ends: every camera but the default forgotten with every undo step, the default current, with no write (the control's clear and the
    /// baseline's restore follow).
    /// </summary>
    public void Clear()
    {
        open = null;
        History.Clear();
        cameras.RemoveAll(camera => camera.Kind != CameraKind.Default);
        Current = cameras[0];
        Note = null;
        ground = 0;
    }

    private string? Add(CameraKind kind, CameraSetup setup, CameraView view, FreeState free, string? name, Vector3? trackRest = null)
    {
        var id = nextId;
        name ??= $"{(kind == CameraKind.Free ? "Free camera" : "Camera")} {id}";
        var camera = new VirtualCamera(id, kind, name.Length > MaxName ? name[..MaxName] : name) { Setup = setup, View = view, Free = free, TrackRest = trackRest };
        cameras.Add(camera);
        if (Select(id) is { } why)
        {
            cameras.Remove(camera);
            return why;
        }
        nextId++;
        return null;
    }
}
