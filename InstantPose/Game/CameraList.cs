namespace InstantPose.Game;

/// <summary>A camera's kind (row 99 of the adoption plan). The free camera (P5.4) and the cutscene camera (P5.6) come later.</summary>
internal enum CameraKind
{
    /// <summary>The game's own camera, nothing set: always first, never deleted, renamed or locked; an edit on it makes a new camera.</summary>
    Default,

    /// <summary>The game camera with saved values: the setup and the view.</summary>
    Game,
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
}

/// <summary>
/// The camera list (rows 98 and 99), Brio's model (<c>Game/Camera/VirtualCameraManager.cs</c>, <c>VirtualCamera.cs</c>, GPL-3.0): one game
/// camera and several saved cameras, each holding a <see cref="CameraSetup"/> and a <see cref="CameraView"/>. A switch saves the camera left
/// (unless it is locked) from the game camera and writes the next one through <see cref="CameraControl.Load"/>, so every write is touched in the
/// baseline and nothing of the camera before is left (Brio's leak at <c>VirtualCamera.cs</c> line 108 kept its widened limits). The default
/// camera is the game's own: switching to it is <see cref="CameraControl.ResetAll"/>, and an edit on it makes a camera from the view first.
/// Create, clone, select, delete, rename, lock and cycle (Ktisis's <c>CameraManager.SetNext</c> and <c>SetPrevious</c>, wrapping round).
/// Kept for one GPose session; P5.5's presets save them. No game access: the offline tests compile this file. Framework thread only.
/// </summary>
internal sealed class CameraList
{
    public const int MaxName = 32;
    public const string DefaultName = "Default";
    public const string DefaultHint = "The default camera is the game's own: a change makes a new camera from the view.";
    public const string LockedRefused = "The camera is locked: unlock it to change it.";
    public const string NoCamera = "There is no such camera.";

    private readonly CameraControl control;
    private readonly List<VirtualCamera> cameras = [];
    private int nextId = 1;

    public CameraList(CameraControl control)
    {
        this.control = control;
        cameras.Add(new VirtualCamera(0, CameraKind.Default, DefaultName));
        Current = cameras[0];
    }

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

    /// <summary>
    /// An edit of the current camera through the control; refused on a locked one. On the default camera, which holds nothing, an edit first
    /// makes a camera from the view (<see cref="Create"/>) and makes it current, so the edit lands there (P5.2's flow: change a property, no Add
    /// first); an edit it refuses takes that camera back again, with no write. A <paramref name="reset"/> on the default camera does nothing:
    /// it is as GPose began already. Why not, or null.
    /// </summary>
    public string? Edit(Func<CameraControl, string?> change, bool reset = false)
    {
        if (EditRefusal is { } refused)
            return refused;
        if (Current.Kind != CameraKind.Default)
            return change(control);
        if (reset)
            return null;
        if (Create() is { } why)
            return why;
        var made = Current;
        if (change(control) is not { } failed)
            return null;
        // The new camera holds the default's view and nothing set: dropping it leaves the game camera as it is.
        cameras.Remove(made);
        Current = cameras[0];
        return failed;
    }

    /// <summary>A new camera from the view now (angles, pan, distance, FoV offset, roll and portrait), nothing else set, made current.</summary>
    public string? Create()
    {
        if (control.Problem is { } why)
            return why;
        if (control.View is not { } view)
            return CameraControl.Unreadable;
        // Locked or the default, the view shown is what the new one starts from.
        return Add(new CameraSetup { Portrait = control.Setup.Portrait }, view, null);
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
        return Add(saved.Setup, saved.View, $"{source.Name} copy");
    }

    /// <summary>
    /// Makes a camera current: the camera left saved from the game camera (unless locked; the default saves nothing), then the next one written,
    /// or everything put back for the default. Nothing changes when the switch is refused.
    /// </summary>
    public string? Select(int id)
    {
        if (Find(id) is not { } target)
            return NoCamera;
        if (target == Current)
            return null;
        if (control.Problem is { } why)
            return why;
        if (Current.Kind == CameraKind.Game && !Current.Locked)
        {
            if (control.View is not { } view)
                return CameraControl.Unreadable;
            Current.Setup = control.Setup;
            Current.View = view;
        }
        if ((target.Kind == CameraKind.Default ? control.ResetAll() : control.Load(target.Setup, target.View)) is { } refused)
            return refused;
        Current = target;
        // An orbit target that went belongs to the camera left.
        Note = null;
        return null;
    }

    /// <summary>The next camera (<paramref name="step"/> 1) or the one before (-1), round the list's ends.</summary>
    public string? Cycle(int step)
    {
        var at = cameras.IndexOf(Current);
        var next = ((at + step) % cameras.Count + cameras.Count) % cameras.Count;
        return Select(cameras[next].Id);
    }

    /// <summary>Deletes a camera; the current one hands over to the default camera first. The default camera stays.</summary>
    public string? Delete(int id)
    {
        if (Find(id) is not { } camera)
            return NoCamera;
        if (camera.Kind == CameraKind.Default)
            return "The default camera can't be deleted.";
        if (camera == Current && Select(0) is { } why)
            return why;
        cameras.Remove(camera);
        return null;
    }

    /// <summary>The camera's name, trimmed, at most <see cref="MaxName"/> characters; empty gives "Camera N" back.</summary>
    public string? Rename(int id, string? name)
    {
        if (Find(id) is not { } camera)
            return NoCamera;
        if (camera.Kind == CameraKind.Default)
            return "The default camera keeps its name.";
        var text = (name ?? string.Empty).Trim();
        camera.Name = text.Length == 0 ? $"Camera {camera.Id}" : text.Length > MaxName ? text[..MaxName] : text;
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
            camera.Setup = control.Setup;
            camera.View = view;
        }
        camera.Locked = locked;
        return null;
    }

    /// <summary>
    /// An orbit target went: every camera orbiting the actor at <paramref name="objectIndex"/> (and at <paramref name="address"/>, when given)
    /// orbits the game's target again, the current one at once, with a note naming them. How many cameras lost their target; 0 the second time.
    /// </summary>
    public int OrbitGone(int objectIndex, nint address = 0)
    {
        bool Matches(ActorId? orbit) => orbit is { } actor && actor.ObjectIndex == objectIndex && (address == 0 || actor.Address == address);
        var names = new List<string>();
        foreach (var camera in cameras)
        {
            var orbit = camera == Current ? control.Setup.Orbit : camera.Setup.Orbit;
            if (!Matches(orbit))
                continue;
            if (camera == Current)
                control.SetOrbit(null);
            // The saved value too: a locked current camera hands it back on the next switch.
            camera.Setup = camera.Setup with { Orbit = null };
            names.Add(camera.Name);
        }
        if (names.Count > 0)
            Note = $"Actor {objectIndex} is gone: {string.Join(", ", names)} {(names.Count == 1 ? "orbits" : "orbit")} the game's target again.";
        return names.Count;
    }

    /// <summary>GPose ends: every camera but the default forgotten, the default current, with no write (the control's clear and the baseline's restore follow).</summary>
    public void Clear()
    {
        cameras.RemoveAll(camera => camera.Kind != CameraKind.Default);
        Current = cameras[0];
        Note = null;
    }

    private string? Add(CameraSetup setup, CameraView view, string? name)
    {
        var id = nextId;
        name ??= $"Camera {id}";
        var camera = new VirtualCamera(id, CameraKind.Game, name.Length > MaxName ? name[..MaxName] : name) { Setup = setup, View = view };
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
