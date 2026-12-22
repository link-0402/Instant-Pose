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

    /// <summary>
    /// A locked camera ignores edits, and leaving it keeps its saved values rather than the view shown. A locked game camera holds its view
    /// against the game's mouse and keys while current (<see cref="CameraControl.Hold"/>).
    /// </summary>
    public bool Locked { get; set; }

    public CameraSetup Setup { get; set; }

    public CameraView View { get; set; }

    /// <summary>Follow's offset when the camera was left (<see cref="CameraControl.TrackRest"/>), so its framing comes back with it; null for none.</summary>
    public Vector3? TrackRest { get; set; }

    /// <summary>A free camera's pose, speed, Move2D and movement switch; unused for the other kinds.</summary>
    public FreeState Free { get; set; }

    /// <summary>
    /// A game camera flown (<see cref="CameraList.Fly"/>): the view's pose when it took off, while it flies, settles back or waits to; null
    /// otherwise. Meanwhile its <see cref="Setup"/>, <see cref="View"/> and <see cref="TrackRest"/> hold its values from before it flew.
    /// </summary>
    public FreePose? FlownFrom { get; set; }

    /// <summary>Where a flown game camera goes back to, once it returned or was left while flying, until it has settled there; null otherwise.</summary>
    public CameraReturn? PlaceAt { get; set; }
}

/// <summary>
/// Where a flown game camera goes back to as a game camera: the flight's pose, FoV offset, roll and portrait; or where a framed one
/// (<see cref="CameraList.Frame"/>) goes, with its <paramref name="Shot"/>.
/// </summary>
internal readonly record struct CameraReturn(FreePose Pose, float Zoom, float Roll, bool Portrait, CameraShot? Shot = null);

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
/// then, takes its values again after each change, and is one step once <see cref="Commit"/> ends it (the camera editor once no widget is held, the
/// Bridge after each call, a switch or an undo before theirs). <see cref="Undo"/> and <see cref="Redo"/> set only the fields the step changed,
/// through the control's setters, so the game's own turns and a free camera's flight since stay; a camera switch, create, delete, rename, lock,
/// a preset load and the free camera's flight are not steps. A game camera can also fly for a while (<see cref="Fly"/>, the hybrid's flight
/// without a free camera of its own) and come back as a game camera where it flew to (<see cref="Leave"/>): its offset (in the camera's own
/// axes) then puts it there, so it orbits its target as before, the offset turning with it, settled over a few updates
/// (<see cref="CameraPlacement"/>, folded in by <see cref="Tick"/>), and the whole flight is one undo step. A locked game camera, while
/// current, holds its view against the game's mouse and keys (<see cref="CameraControl.Hold"/>), from a switch to it or its lock until a
/// switch away or its unlock. One-click framing's shots are CameraList.Framing.cs. No game access: the offline tests compile this file. Framework thread only.
/// </summary>
internal sealed partial class CameraList
{
    public const int MaxName = 32;
    public const string DefaultName = "Default";
    public const string DefaultHint = "The default camera is the game's. Changing it makes a new camera from the view.";
    public const string LockedRefused = "The camera is locked. Unlock it to make changes.";
    public const string NoCamera = "That camera doesn't exist.";
    public const string FlyingRefused = "Leave the free camera or return the flying one to add a camera from the view, or add a free camera instead.";
    public const string NoAnchor = "This preset is placed relative to the GPose target or your character, and neither is present.";
    public const string ReturnFirst = "Return the camera to normal first.";
    public const string SettlingRefused = "The camera is settling into place.";
    public const string AlreadyFlying = "The camera is flying already.";
    public const string TooSteep = "The camera can't pitch that steeply, so it looks as far up or down as it can.";
    public const string NotSettled = "The camera couldn't settle where it flew to, so it stays where it got to.";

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

    /// <summary>Whether the current camera has a step to undo now (a gesture still open that changed something counts); none while it is flown.</summary>
    public bool CanUndo => EditRefusal == null && Current.FlownFrom == null &&
                           (History.UndoCount(Current.Id) > 0 ||
                            open is { } gesture && gesture.Camera == Current.Id && !CameraSaved.Same(Current.Kind, gesture.Before, gesture.After));

    /// <summary>Whether the current camera has a step to redo now; none while it is flown.</summary>
    public bool CanRedo => EditRefusal == null && Current.FlownFrom == null && History.RedoCount(Current.Id) > 0;

    /// <summary>Whether the current camera is a game camera flying (<see cref="Fly"/>), not yet returned.</summary>
    public bool Flying => Current.FlownFrom != null && Current.PlaceAt == null && control.Flight != null;

    /// <summary>The cameras, the default first, then in the order made.</summary>
    public IReadOnlyList<VirtualCamera> Cameras => cameras;

    public VirtualCamera Current { get; private set; }

    /// <summary>
    /// The last orbit target that went, with the cameras it was taken from, or why a flown camera settled short of its pose; null until then,
    /// and after a switch or <see cref="Clear"/>.
    /// </summary>
    public string? Note { get; private set; }

    /// <summary>Why the current camera can't be edited now (locked, settling back after a flight, or another GPose Together member editing it), or null.</summary>
    public string? EditRefusal => Current.Locked ? LockedRefused : Current.PlaceAt != null ? SettlingRefused : HeldBy?.Invoke(Current.Id);

    /// <summary>
    /// Why a camera by its id is being edited by someone else (GPose Together's soft lock, <c>TogetherLocks.Refusal</c>), or null; null while
    /// Together isn't running. Only edits refuse on it (<see cref="EditRefusal"/>): a lobby's own changes of the camera never go through them.
    /// </summary>
    public Func<int, string?>? HeldBy { get; set; }

    public VirtualCamera? Find(int id) => cameras.FirstOrDefault(camera => camera.Id == id);

    /// <summary>
    /// The saved values of <paramref name="camera"/>: for the current one, unless locked, the game camera's now (its setup and view), as a
    /// switch would save them. A flown game camera's are its values from before it flew, until it has settled back: what a clone, a preset or a
    /// scene takes of it meanwhile, even when it was left in flight and waits to go back. Null when the current one's can't be read.
    /// </summary>
    public (CameraSetup Setup, CameraView View)? Saved(VirtualCamera camera) =>
        camera != Current || camera.Locked || camera.FlownFrom != null ? (camera.Setup, camera.View)
        : control.View is { } view ? (control.Setup, view) : null;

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
    /// A flown game camera's values from before it flew, until it has settled back (<see cref="Saved"/>). Null when the camera can't be read.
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
    /// A new camera from <paramref name="record"/> (anchor None: its positions the world's), added to the list without a switch, so the view
    /// stays as it is: GPose Together's cameras from other players. No orbit or tracking; not an undo step. Its id.
    /// </summary>
    public int Keep(CameraRecord record)
    {
        var placed = CameraRecords.Place(record, Vector3.Zero)!.Value;
        var id = nextId++;
        var free = record.Kind == CameraKind.Free;
        cameras.Add(new VirtualCamera(id, free ? CameraKind.Free : CameraKind.Game, record.Name.Length > MaxName ? record.Name[..MaxName] : record.Name)
        {
            Setup = free ? new CameraSetup { Portrait = placed.Setup.Portrait } : placed.Setup,
            View = placed.View,
            Free = free ? placed.Free with { Speed = FreeCameraMotion.ClampSpeed(placed.Free.Speed) } : default,
        });
        return id;
    }

    /// <summary>
    /// Whether the current camera takes another GPose Together member's values at once (<see cref="TakeRemote"/>): a game or free camera that
    /// isn't locked, flown or settling back. Otherwise their change waits until you switch away.
    /// </summary>
    public bool TakesRemote => Current.Kind != CameraKind.Default && !Current.Locked && Current.FlownFrom == null && Current.PlaceAt == null;

    /// <summary>
    /// Another GPose Together member's values for the current camera, so the view follows theirs: only the fields that differ from the view now
    /// written through the control's setters, as an undo writes them (<see cref="Put"/>), and saved into the camera. The orbit and tracking stay
    /// this client's own (they name actors its own way); a free camera takes its pose, speed, switches, FoV offset, roll and portrait. Not an undo
    /// step: a gesture open ends first as its own. Refused while the camera doesn't take them (<see cref="TakesRemote"/>). Why not, or null.
    /// </summary>
    public string? TakeRemote(CameraSetup setup, CameraView view, FreeState free)
    {
        if (!TakesRemote)
            return Current.Kind == CameraKind.Default ? DefaultHint : EditRefusal ?? ReturnFirst;
        if (control.Problem is { } why)
            return why;
        Commit();
        if (Snap(Current) is not { } now)
            return CameraControl.Unreadable;
        var isFree = Current.Kind == CameraKind.Free;
        var to = new CameraSaved(isFree ? new CameraSetup { Portrait = setup.Portrait } : setup with { Orbit = now.Setup.Orbit, Track = now.Setup.Track }, view,
            isFree ? free with { Speed = FreeCameraMotion.ClampSpeed(free.Speed) } : default);
        var refused = Put(now, to);
        Current.Setup = to.Setup;
        Current.View = to.View;
        if (isFree)
            Current.Free = to.Free;
        return refused;
    }

    /// <summary>
    /// The change through the control, in the gesture open on the current camera (one opened from its values now when none is): the camera read
    /// just before and after it, and only what it moved folded into the gesture (<see cref="CameraSaved.Fold"/>). A flown game camera's edits
    /// in flight are no step: its return makes the whole flight one.
    /// </summary>
    private string? Change(Func<CameraControl, string?> change)
    {
        if (Current.FlownFrom != null)
            return change(control);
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
        if (Current.FlownFrom != null)
            return ReturnFirst;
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
        // Together, so neither folds into the other on the way (a fixed camera keeps no offset).
        Set(from.Setup.Offset != to.Setup.Offset || from.Setup.Fixed != to.Setup.Fixed, () => control.SetPosition(to.Setup.Offset, to.Setup.Fixed));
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

    /// <summary>
    /// Flies the current game camera for a while (the Fly button), as a free camera flies (<see cref="CameraControl.Fly"/>): from the view now,
    /// at its eye looking where it looks (<see cref="CameraControl.ViewPose"/>), with its FoV offset, roll and portrait, at
    /// <paramref name="speed"/> metres a second, the keys moving it when <paramref name="moves"/>. It stays a game camera, and keeps its values
    /// from before (its setup with the offset, fixed position, limits, orbit, tracking and ortho, its view and Follow's offset), which
    /// <see cref="Saved"/> gives meanwhile. In flight the FoV offset, roll, portrait and the flight's own values take edits, as a free camera's do,
    /// and none is an undo step; <see cref="Leave"/> puts it back as a game camera where it flew to. On the default camera it flies a new camera
    /// made from the view (<see cref="Create"/>), taken back when the flight is refused. Refused on a locked camera, one settling back, while a
    /// camera flies and while the camera can't be set. Why not, or null.
    /// </summary>
    public string? Fly(float speed, bool moves)
    {
        if (EditRefusal is { } refused)
            return refused;
        if (control.Problem is { } why)
            return why;
        if (control.Flight != null)
            return AlreadyFlying;
        var made = Current.Kind == CameraKind.Default;
        if (made && Create() is { } notMade)
            return notMade;
        Commit();
        var camera = Current;
        var setup = control.Setup;
        var rest = control.TrackRest;
        string? Dropped(string problem)
        {
            // The new camera holds the default's view and nothing set: dropping it leaves the game camera as it is (as Edit does).
            if (made)
            {
                cameras.Remove(camera);
                Current = cameras[0];
            }
            return problem;
        }
        if (control.View is not { } view || control.ViewPose is not { } pose)
            return Dropped(CameraControl.Unreadable);
        if (control.Fly(new CameraSetup { Portrait = setup.Portrait }, view, new FreeState(pose, FreeCameraMotion.ClampSpeed(speed), false, moves)) is { } notFlown)
            return Dropped(notFlown);
        camera.Setup = setup;
        camera.View = view;
        camera.TrackRest = rest;
        camera.FlownFrom = pose;
        return null;
    }

    /// <summary>The flying game camera back as a game camera where it flew to: the flight's pose, FoV offset, roll and portrait, placed (<see cref="Place"/>).</summary>
    private string? Return() => control.Flight is { } flight && control.View is { } view
        ? Place(Current, new CameraReturn(flight.Pose, view.Zoom, flight.Roll, flight.Portrait))
        : control.Problem ?? CameraControl.Unreadable;

    /// <summary>
    /// A flown game camera written as a game camera again (<see cref="CameraControl.Load"/>): its values from before it flew, with the FoV offset,
    /// roll and portrait of <paramref name="at"/>, and its angles turned from where it took off as far as the flight turned, a first guess (the
    /// game's pitch differs from <c>DirV</c> by a gap that varies). Its pitch limits are lifted when that guess is past them. Then the control's
    /// placement settles it at the pose over the next updates (<see cref="CameraControl.StartPlacement"/>), lifting the limits too when a turn
    /// needs it and holding at the lifted ones past them (with a note), and <see cref="Tick"/> folds it into the offset. Follow takes a new
    /// offset. Why not, or null.
    /// </summary>
    private string? Place(VirtualCamera camera, CameraReturn at)
    {
        var from = camera.FlownFrom ?? at.Pose;
        var angle = camera.View.Angle + new Vector2(CameraMaths.Wrap(at.Pose.Yaw - from.Yaw), at.Pose.Pitch - from.Pitch);
        var (setup, view) = at.Shot is { } shot ? Framed(camera, shot) : (camera.Setup, camera.View);
        if (control.Load(setup with { Portrait = at.Portrait }, view with { Angle = angle, Zoom = at.Zoom, Roll = at.Roll }) is { } why)
            return why;
        if (!control.Setup.DelimitPitch && control.Live is { } now && CameraMaths.Clamp(angle.Y, now.DirVMin, now.DirVMax) != angle.Y &&
            control.SetDelimitPitch(true) == null)
            control.SetAngle(angle);
        if (control.StartPlacement(at.Pose) is { } refused)
            return refused;
        camera.PlaceAt = at;
        return null;
    }

    /// <summary>
    /// Each framework tick in GPose, before the game's update: a placement settling a flown game camera back (<see cref="Place"/>) that held a
    /// turn at pitch limits that aren't lifted lifts them and goes on; one that is done is folded into the camera's offset
    /// (<see cref="CameraControl.SettlePlacement"/>), with a note when it couldn't pitch that far, and the flight becomes one undo step, from the
    /// camera's values before it flew to its values now. Nothing while the camera can't be set (another camera active): it waits, the ticks
    /// toward giving up not counted, and folds once the camera can be set again.
    /// </summary>
    public void Tick()
    {
        if (control.Placement is not { } placement || Current.PlaceAt == null || control.Problem != null)
            return;
        placement.Waited();
        if (!placement.Done)
        {
            if (placement.Blocked && !control.Setup.DelimitPitch)
                control.SetDelimitPitch(true);
            return;
        }
        var before = Snap(Current);
        if (!control.SettlePlacement())
            return;
        if (placement.GaveUp)
            Note = Framing ? ShotNotSettled : NotSettled;
        else if (placement.Blocked)
            Note = TooSteep;
        Current.FlownFrom = null;
        Current.PlaceAt = null;
        Commit();
        if (before is { } from && Snap(Current) is { } to && !CameraSaved.Same(Current.Kind, from, to))
            History.Push(Current.Id, new CameraStep(from, to));
    }

    /// <summary>
    /// A copy of a camera's saved values (the current one's as shown, unless it is locked), unlocked, made current. Refused on a flown game
    /// camera until it has settled back.
    /// </summary>
    public string? Clone(int id)
    {
        if (Find(id) is not { } source)
            return NoCamera;
        if (source.Kind == CameraKind.Default)
            return "The default camera can't be duplicated. Add a camera to copy the view.";
        if (source.FlownFrom != null)
            return ReturnFirst;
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
    /// A flown game camera left saves nothing: it keeps its values from before it flew and where it flew to, and settles there when it is current
    /// again (<see cref="Place"/>). Nothing changes when the switch is refused. A gesture open ends first.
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
        CameraReturn? leaving = null;
        if (Flying)
        {
            if (control.Flight is not { } flown || control.View is not { } view)
                return CameraControl.Unreadable;
            leaving = new CameraReturn(flown.Pose, view.Zoom, flown.Roll, flown.Portrait);
        }
        else if (Current.Kind != CameraKind.Default && !Current.Locked && Current.FlownFrom == null)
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
            _ when target.PlaceAt is { } at => Place(target, at),
            _ => control.Load(target.Setup, target.View, target.TrackRest),
        };
        if (refused != null)
            return refused;
        if (leaving != null)
            Current.PlaceAt = leaving;
        if (Current.Kind != CameraKind.Free)
            ground = Current.Id;
        Current = target;
        // An orbit target that went belongs to the camera left.
        Note = null;
        HoldLocked();
        return null;
    }

    /// <summary>
    /// The current camera's view held against the game's input while it is a locked game camera (none can be flown or settling); let go
    /// otherwise. A hold refused (the update hook can't run it) leaves the lock as it is, edits refused, and says why in <see cref="Note"/>.
    /// </summary>
    private void HoldLocked()
    {
        if (control.Hold(Current is { Kind: CameraKind.Game, Locked: true, FlownFrom: null, PlaceAt: null }) is { } why)
            Note = why;
    }

    /// <summary>
    /// Leaves the free camera for the last current camera that wasn't free (the default when it went); a flying game camera returns as a game
    /// camera where it flew to (<see cref="Place"/>). Nothing on another camera.
    /// </summary>
    public string? Leave() => Current.Kind == CameraKind.Free ? Select(Find(ground) is { Kind: not CameraKind.Free } back ? back.Id : 0)
        : Flying ? Return()
        : null;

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

    /// <summary>
    /// Locks or unlocks a camera. Locking the current one saves the view shown, which it then keeps: a game camera's is held against the game's
    /// mouse and keys until it is unlocked or left. Refused on a flown game camera until it has settled back.
    /// </summary>
    public string? SetLocked(int id, bool locked)
    {
        if (Find(id) is not { } camera)
            return NoCamera;
        if (camera.Kind == CameraKind.Default)
            return "The default camera can't be locked.";
        if (locked == camera.Locked)
            return null;
        if (camera.FlownFrom != null)
            return ReturnFirst;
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
        // A locked free camera neither moves nor turns; a locked game camera holds its view.
        if (camera == Current && control.Flight is { } flying)
            flying.Locked = locked;
        if (camera == Current)
            HoldLocked();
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
            // A flown game camera's orbit and tracking are in its values from before it flew.
            var setup = camera == Current && camera.FlownFrom == null ? control.Setup : camera.Setup;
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
            parts.Add($"{string.Join(", ", names)} {(names.Count == 1 ? "orbits" : "orbit")} the GPose target again");
        if (tracking.Count > 0)
            parts.Add($"{string.Join(", ", tracking)} no longer {(tracking.Count == 1 ? "tracks" : "track")} bones");
        if (parts.Count > 0)
            Note = $"An actor is gone: {string.Join("; ", parts)}.";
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
