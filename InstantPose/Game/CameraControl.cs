using System.Numerics;

namespace InstantPose.Game;

/// <summary>A game camera property the camera editor and the Bridge set and reset one at a time.</summary>
internal enum CameraProperty
{
    Angle,
    Pan,
    Distance,
    Zoom,
    Roll,
    Portrait,
    Offset,
    Fixed,
    DelimitDistance,
    DelimitPitch,
    Collision,
    Orbit,
    Tracking,
    Ortho,
}

/// <summary>
/// What the user set on the game camera beyond its own fields: the position offset (Brio's) and fixed position (Ktisis's), the lifted
/// distance and pitch limits, collision off, portrait (a quarter turn on the roll), the orbit target (Ktisis's: a tracked actor the camera
/// turns about in place of the game's target), the tracked bones (Ktisis's tracking, row 106) and the orthographic view with the height it
/// shows in metres (Ktisis's, row 104; the height 0 while off). The default is nothing set.
/// </summary>
internal readonly record struct CameraSetup(Vector3 Offset, Vector3? Fixed, bool DelimitDistance, bool DelimitPitch, bool NoCollision, bool Portrait,
    ActorId? Orbit = null, CameraTrack? Track = null, bool Ortho = false, float OrthoHeight = 0);

/// <summary>
/// A camera's view as a camera switch saves and writes it: the angles (<c>DirH</c>, <c>DirV</c>), pan, distance, the FoV offset (the
/// camera's <c>Zoom</c>) and the user's roll, portrait's quarter turn taken off (the setup's <c>Portrait</c> puts it back on).
/// </summary>
internal readonly record struct CameraView(Vector2 Angle, Vector2 Pan, float Distance, float Zoom, float Roll)
{
    public bool Finite => CameraMaths.Finite(Angle) && CameraMaths.Finite(Pan) && CameraMaths.Finite(Distance) && CameraMaths.Finite(Zoom) && CameraMaths.Finite(Roll);
}

/// <summary>
/// What the camera hooks' detours do, handed over whole so a detour reads one consistent plan: the camera they may change (the baseline's;
/// 0 for none), where to put it, the pitch limits to hold before the game's update, collision off, the actor to orbit, the free camera
/// flying it, the cutscene whose view the scene view hook writes, the bones the camera aims at or follows, the orthographic height the
/// update hook holds (null for the game's perspective), and a flown game camera settling back (its offset taking the setup's place meanwhile).
/// Each hook is on only while its plan needs it.
/// </summary>
internal sealed record CameraPlan(nint Camera, Vector3 Offset, Vector3? Fixed, Vector2? Pitch, bool NoCollision, ActorId? Orbit = null, FreeFlight? Flight = null,
    CutsceneView? Cutscene = null, CameraTracking? Tracking = null, float? Ortho = null, CameraPlacement? Placement = null)
{
    public static readonly CameraPlan None = new(0, Vector3.Zero, null, null, false);

    /// <summary>The update hook: an offset, a fixed position, widened pitch limits, a free camera, tracked bones, the orthographic view or a placement.</summary>
    public bool NeedsUpdate => Camera != 0 && (Offset != Vector3.Zero || Fixed != null || Pitch != null || Flight != null || Tracking != null || Ortho != null ||
                                               Placement != null);

    /// <summary>The collision hook: collision off.</summary>
    public bool NeedsCollision => Camera != 0 && NoCollision;

    /// <summary>The orbit hook: an orbit target.</summary>
    public bool NeedsOrbit => Camera != 0 && Orbit != null;

    /// <summary>The scene view hook: a cutscene plays.</summary>
    public bool NeedsSceneView => Camera != 0 && Cutscene != null;

    /// <summary>Whether the update detour moves the camera.</summary>
    public bool Moves => Offset != Vector3.Zero || Fixed != null;
}

/// <summary>
/// The orbit hook's choice (the camera's <c>GetCameraTargetObject</c>, Ktisis's <c>CameraModule.CameraTargetDetour</c>, which answers every
/// camera and follows the index alone): the plan's actor only for the plan's camera while it is the active one (the virtual table is shared
/// with other cameras), and only while the actor is still tracked at its index and address. No game access: the offline tests compile this
/// file.
/// </summary>
internal static class CameraOrbit
{
    /// <summary>
    /// What the detour returns for <paramref name="caller"/>: the actor's address from <paramref name="resolve"/> (0 when it isn't tracked at
    /// its index and address now), or 0 for the game's own target; <c>Lost</c> when it was our camera asking for an actor that is gone.
    /// </summary>
    public static (nint Target, bool Lost) Target(CameraPlan plan, nint caller, nint active, Func<ActorId, nint> resolve)
    {
        if (plan.Orbit is not { } actor || plan.Camera == 0 || caller != plan.Camera || caller != active)
            return (0, false);
        var target = resolve(actor);
        return (target, target == 0);
    }
}

/// <summary>
/// The orthographic view (row 104; Ktisis's <c>EditorCamera</c> ortho switch, GPL-3.0, behaviour only): the render camera's <c>IsOrtho</c> and
/// <c>OrthoHeight</c>, the full height the picture shows in metres. The game builds its projection from them every frame and never resets them,
/// not even when GPose ends (the vault's probe of 2026-12-06), so only the baseline's put-back turns ours off. No game access: the offline
/// tests compile this file.
/// </summary>
internal static class CameraOrtho
{
    /// <summary>The height slider's range, in metres.</summary>
    public const float MinHeight = 0.2f, MaxHeight = 30;

    public static float Clamp(float height) => Math.Clamp(height, MinHeight, MaxHeight);

    /// <summary>
    /// The height a perspective view of <paramref name="fov"/> (the camera's FoV with its offset, as the picture shows it) shows at
    /// <paramref name="distance"/>: 2 × distance × tan(FoV / 2), held inside the slider's range, so turning ortho on keeps the framing.
    /// </summary>
    public static float Start(float distance, float fov) => Clamp(2 * distance * MathF.Tan(fov / 2));

    /// <summary>
    /// After the game's update of <paramref name="caller"/>: the plan's orthographic height written, ortho on, only for the plan's camera while
    /// it is the active one, and only when either differs. Never writes ortho off (the control's put-back does, only when we turned it on).
    /// Whether it wrote.
    /// </summary>
    public static bool After(CameraPlan plan, ICameraGame game, nint caller)
    {
        if (plan.Ortho is not { } height || plan.Camera == 0 || caller != plan.Camera || caller != game.ActiveCamera || game.Read(caller) is not { } now)
            return false;
        if (now.IsOrtho && now.OrthoHeight == height)
            return false;
        game.Write(caller, now with { IsOrtho = true, OrthoHeight = height }, CameraFields.Ortho);
        return true;
    }
}

/// <summary>The camera hooks as the camera control drives them (<c>CameraHooks</c>). Framework thread only.</summary>
internal interface ICameraSwitches
{
    /// <summary>Hands the detours <paramref name="plan"/> and turns each hook on while the plan needs it, off otherwise.</summary>
    void Apply(CameraPlan plan);

    /// <summary>Why a free camera can't fly now (the update hook unavailable, not made, or made for another camera's update), or null.</summary>
    string? FlightProblem => null;

    /// <summary>Why a cutscene can't play now (the scene view hook unavailable, the matrix load not found), or null.</summary>
    string? CutsceneProblem => null;
}

/// <summary>The camera control's pure maths. No game access: the offline tests compile this file.</summary>
internal static class CameraMaths
{
    /// <summary>Portrait's turn of the roll (Brio's <c>VirtualCamera.TogglePortraitMode</c>).</summary>
    public const float Quarter = MathF.PI / 2;

    /// <summary>Lifted distance limits: Brio's (<c>VirtualCamera.cs</c>, <c>DelimitCameraStart</c>).</summary>
    public static readonly Vector2 WideDistance = new(0, 500);

    /// <summary>
    /// Lifted pitch limits (<c>DirVMin</c>, <c>DirVMax</c>): Ktisis's (<c>EditorCamera.cs</c>, <c>SetDelimited</c>). The vault measured the game's
    /// own view peaking at DirV 1.56 and turning over the pole past it, so a little short of that.
    /// </summary>
    public static readonly Vector2 WidePitch = new(-1.5f, 1.5f);

    /// <summary>
    /// The field of view the FoV offset (the camera's <c>Zoom</c>, added to its <c>FoV</c>) may reach in all, 1 to 165 degrees. Brio's slider
    /// takes the offset from -44 to 120 degrees, which with the game's 0.78 rad (44.7 degrees) is about the same span; here it follows the
    /// camera's own FoV, so the sum never reaches 0.
    /// </summary>
    public const float MinFoV = MathF.PI / 180, MaxFoV = 165 * MathF.PI / 180;

    /// <summary>The FoV offsets allowed on a camera whose own FoV is <paramref name="fov"/>.</summary>
    public static (float Min, float Max) ZoomRange(float fov) => (MinFoV - fov, MaxFoV - fov);

    /// <summary>An angle in -pi to pi.</summary>
    public static float Wrap(float angle) => MathF.IEEERemainder(angle, MathF.Tau);

    /// <summary>The game's roll for the user's <paramref name="roll"/>, with portrait's quarter turn on it.</summary>
    public static float GameRoll(float roll, bool portrait) => Wrap(roll + (portrait ? Quarter : 0));

    /// <summary>The user's roll in the game's <paramref name="gameRoll"/>, portrait's quarter turn taken off.</summary>
    public static float UserRoll(float gameRoll, bool portrait) => Wrap(gameRoll - (portrait ? Quarter : 0));

    /// <summary>
    /// Where the update detour puts the camera after the game's update (Ktisis's <c>EditorCamera.WritePosition</c>; Brio's offset alone in
    /// <c>CameraService.CameraUpdateDetour</c>): the fixed position, or the game's, plus the offset, with the look-at moved as far, so the
    /// camera keeps looking the same way.
    /// </summary>
    public static (Vector3 Position, Vector3 LookAt) Place(Vector3 position, Vector3 lookAt, Vector3 offset, Vector3? fixedAt)
    {
        var placed = (fixedAt ?? position) + offset;
        return (placed, lookAt + (placed - position));
    }

    /// <summary>The fixed position that keeps the camera where it is shown now, the offset on it (Ktisis's <c>CameraWindow.DrawFixedPosition</c>).</summary>
    public static Vector3 FixedFrom(Vector3 shown, Vector3 offset) => shown - offset;

    /// <summary><paramref name="value"/> held between two limits given either way round.</summary>
    public static float Clamp(float value, float a, float b) => MathF.Min(MathF.Max(value, MathF.Min(a, b)), MathF.Max(a, b));

    public static bool Finite(float value) => float.IsFinite(value);

    public static bool Finite(Vector2 value) => float.IsFinite(value.X) && float.IsFinite(value.Y);

    public static bool Finite(Vector3 value) => float.IsFinite(value.X) && float.IsFinite(value.Y) && float.IsFinite(value.Z);
}

/// <summary>
/// The game camera's properties (rows 102, 103, 105 and 107 of the adoption plan), on the camera GPose began with. Each field is written
/// through <see cref="Write"/>, which first touches it in the baseline, so the restore at GPose end and on unload puts it back; a reset puts
/// the baseline's value back. Angle, pan, distance, the FoV offset and roll are the camera's own fields, as Brio's camera editor sets them
/// (<c>UI/Controls/Editors/CameraEditor.cs</c>, <c>Game/Camera/VirtualCamera.cs</c>, GPL-3.0). The offset and the fixed position are written by
/// the update hook after the game's update (Ktisis's <c>EditorCamera.WritePosition</c>, GPL-3.0); lifted pitch limits are held there too, before
/// it. Lifting the limits widens the baseline's, and putting them back writes the baseline's, never limits taken when they were lifted (Brio's
/// leak, <c>VirtualCamera.cs</c> line 108). Collision off is the collision hook (Ktisis's <c>CameraModule.CameraCollideDetour</c>), the orbit
/// target the orbit hook (Ktisis's <c>CameraTargetDetour</c>); the tracked bones (<see cref="SetTracking"/>) the update hook again, after the
/// game's update (<see cref="CameraTracking"/>; the user's ruling of 2026-12-05: no hook of its own). The orthographic view (<see cref="SetOrtho"/>)
/// is written at once and held by the update hook after the game's update (<see cref="CameraOrtho"/>), its two fields touched first like every
/// other, so the put-back that ends it, a camera switch's and the restore at GPose end and on unload turn it off. A camera switch of the camera list writes a whole camera at once
/// (<see cref="Load"/>), and a free camera flies it (<see cref="Fly"/>, a <see cref="FreeFlight"/> in the plan). While one flies, only the FoV
/// offset, roll, portrait and the free camera's own values apply; the rest are refused. A cutscene (<see cref="CutscenePlayer"/>) plays over
/// the camera through <see cref="StartCutscene"/>, <see cref="CutsceneFrame"/> and <see cref="EndCutscene"/>; meanwhile everything else is
/// refused (<see cref="Problem"/>), so no camera, preset or step takes the cutscene's FoV as its own. Every change hands the hooks a new
/// <see cref="CameraPlan"/>, so each is on only while needed. A flown game camera's return loads it (<see cref="Load"/>) and settles it at the
/// pose it flew to (<see cref="StartPlacement"/>, a <see cref="CameraPlacement"/> in the plan, its tracking held off meanwhile), and
/// <see cref="SettlePlacement"/> folds the result into the offset. No game access: the offline tests compile this file. Framework thread only.
/// </summary>
/// <param name="bones">The tracked bones, sampled once when a tracking is made, so the camera's first update has a point; none in tests that don't track.</param>
internal sealed class CameraControl(ICameraGame game, CameraBaseline baseline, ICameraSwitches switches, ICameraBones? bones = null)
{
    public const string NoBaseline = "Enter GPose to change the camera.";
    public const string OtherCamera = "Another camera is active, so it's left alone.";
    public const string Unreadable = "Couldn't read the camera.";
    public const string NotFinite = "Enter valid numbers.";
    public const string NotForFree = "This doesn't apply to a free camera.";
    public const string NotFlying = "Only free cameras have this.";
    public const string CutscenePlaying = "A cutscene is playing. Stop it first.";
    public const string CutsceneForFree = "Exit the free camera before playing a cutscene.";
    public const string CutsceneSettling = "Wait for the camera to settle.";

    private CutsceneView? cutscene;
    // The camera's FoV offset before the cutscene first wrote one, and whether a camera feature had touched it then; null until that write.
    private (float Zoom, bool Touched)? zoomBefore;
    // The tracking handed to the update hook: kept while the setup's tracking and the camera stay the same, so Follow keeps where it began.
    private CameraTracking? tracking;

    public CameraSetup Setup { get; private set; }

    /// <summary>The free camera flying the game camera now, or null.</summary>
    public FreeFlight? Flight { get; private set; }

    /// <summary>The flown game camera settling back at its pose now, or null.</summary>
    public CameraPlacement? Placement { get; private set; }

    /// <summary>The cutscene playing on the camera now, or null.</summary>
    public CutsceneView? Cutscene => cutscene;

    /// <summary>The plan last handed to the hooks.</summary>
    public CameraPlan Plan { get; private set; } = CameraPlan.None;

    /// <summary>Follow's offset kept by the tracking now (<see cref="CameraTracking.Rest"/>), which a camera switch saves with the camera left; null without.</summary>
    public Vector3? TrackRest => tracking?.Rest;

    /// <summary>Why nothing can be set now, or null: no baseline, another camera, or a cutscene playing.</summary>
    public string? Problem => BaseProblem ?? (cutscene != null ? CutscenePlaying : null);

    /// <summary>Why the camera can't be written now (no baseline, another camera), whatever plays, or null.</summary>
    private string? BaseProblem => !baseline.Taken ? NoBaseline : game.ActiveCamera != baseline.Address ? OtherCamera : null;

    /// <summary>The camera's values when it can be set; null otherwise.</summary>
    public CameraValues? Live => Problem == null ? game.Read(game.ActiveCamera) : null;

    /// <summary>
    /// The pose a free camera made now would start from: the free camera's own while one flies, else the eye of the view shown (the view
    /// matrix's inverse) looking along the scene camera's look-at (Instant Edit's <c>FreeCamera.TurnOn</c>). Null when it can't be read.
    /// </summary>
    public FreePose? ViewPose
    {
        get
        {
            if (Flight is { } flight)
                return flight.Pose;
            if (Problem != null)
                return null;
            var camera = game.ActiveCamera;
            if (game.Eye(camera) is not { } eye || game.ReadScene(camera) is not { } scene)
                return null;
            var pose = FreeCameraMotion.From(eye, eye + (scene.LookAt - scene.Position));
            return FreeCameraMotion.Finite(pose) ? pose : null;
        }
    }

    /// <summary>Whether the property differs from the camera GPose began with by our doing: what a reset would undo.</summary>
    public bool Changed(CameraProperty property) => Flight is { } flight ? property switch
    {
        CameraProperty.Zoom => (baseline.Touched & CameraFields.Zoom) != 0,
        CameraProperty.Roll => flight.Roll != 0,
        CameraProperty.Portrait => Setup.Portrait,
        _ => false,
    } : property switch
    {
        CameraProperty.Angle => (baseline.Touched & (CameraFields.DirH | CameraFields.DirV)) != 0,
        CameraProperty.Pan => (baseline.Touched & CameraFields.Pan) != 0,
        CameraProperty.Distance => (baseline.Touched & CameraFields.Distance) != 0,
        CameraProperty.Zoom => (baseline.Touched & CameraFields.Zoom) != 0,
        CameraProperty.Roll => (baseline.Touched & CameraFields.Roll) != 0,
        CameraProperty.Portrait => Setup.Portrait,
        CameraProperty.Offset => Setup.Offset != Vector3.Zero,
        CameraProperty.Fixed => Setup.Fixed != null,
        CameraProperty.DelimitDistance => Setup.DelimitDistance,
        CameraProperty.DelimitPitch => Setup.DelimitPitch,
        CameraProperty.Collision => Setup.NoCollision,
        CameraProperty.Orbit => Setup.Orbit != null,
        CameraProperty.Tracking => Setup.Track != null,
        CameraProperty.Ortho => Setup.Ortho,
        _ => false,
    };

    /// <summary>
    /// The camera's view now (its angles, pan, distance, FoV offset and the user's roll; a free camera's own roll) when it can be set; null
    /// otherwise.
    /// </summary>
    public CameraView? View => Live is { } now
        ? new CameraView(new Vector2(now.DirH, now.DirV), now.Pan, now.Distance, now.Zoom, Flight?.Roll ?? CameraMaths.UserRoll(now.Roll, Setup.Portrait))
        : null;

    /// <summary>Turns the camera: <c>DirH</c> wrapped, <c>DirV</c> held inside the camera's pitch limits.</summary>
    public string? SetAngle(Vector2 angle) => Flight != null ? NotForFree : CameraMaths.Finite(angle)
        ? Write(CameraFields.DirH | CameraFields.DirV, now => now with { DirH = CameraMaths.Wrap(angle.X), DirV = CameraMaths.Clamp(angle.Y, now.DirVMin, now.DirVMax) })
        : NotFinite;

    public string? SetPan(Vector2 pan) => Flight != null ? NotForFree : CameraMaths.Finite(pan)
        ? Write(CameraFields.Pan, now => now with { Pan = new Vector2(CameraMaths.Wrap(pan.X), CameraMaths.Wrap(pan.Y)) })
        : NotFinite;

    /// <summary>The distance from the target, held inside the camera's distance limits.</summary>
    public string? SetDistance(float distance) => Flight != null ? NotForFree : CameraMaths.Finite(distance)
        ? Write(CameraFields.Distance, now => now with { Distance = CameraMaths.Clamp(distance, now.MinDistance, now.MaxDistance) })
        : NotFinite;

    /// <summary>The FoV offset (radians added to the camera's FoV), held inside <see cref="CameraMaths.ZoomRange"/>.</summary>
    public string? SetZoom(float zoom) => CameraMaths.Finite(zoom)
        ? Write(CameraFields.Zoom, now =>
        {
            var (min, max) = CameraMaths.ZoomRange(now.FoV);
            return now with { Zoom = CameraMaths.Clamp(zoom, min, max) };
        })
        : NotFinite;

    /// <summary>The user's roll; portrait's quarter turn goes on top. A free camera's rolls its own up vector, not the game camera's field.</summary>
    public string? SetRoll(float roll)
    {
        if (!CameraMaths.Finite(roll))
            return NotFinite;
        if (Flight is not { } flight)
            return Write(CameraFields.Roll, now => now with { Roll = CameraMaths.GameRoll(roll, Setup.Portrait) });
        if (Problem is { } why)
            return why;
        flight.Roll = CameraMaths.Wrap(roll);
        return null;
    }

    /// <summary>Portrait on or off: a quarter turn added to or taken off the roll, as Brio's toggle does; a free camera's turns its keys and turn too.</summary>
    public string? SetPortrait(bool on)
    {
        if (Flight is { } flight)
        {
            if (Problem is { } problem)
                return problem;
            flight.Portrait = on;
            Setup = Setup with { Portrait = on };
            return null;
        }
        if (on == Setup.Portrait)
            return Problem;
        var why = Write(CameraFields.Roll, now => now with { Roll = CameraMaths.Wrap(now.Roll + (on ? CameraMaths.Quarter : -CameraMaths.Quarter)) });
        if (why == null)
            Setup = Setup with { Portrait = on };
        return why;
    }

    /// <summary>The offset added to the camera's position, in world axes.</summary>
    public string? SetOffset(Vector3 offset)
    {
        if (Flight != null)
            return NotForFree;
        if (!CameraMaths.Finite(offset))
            return NotFinite;
        if (Problem is { } why)
            return why;
        Setup = Setup with { Offset = offset };
        Sync();
        return null;
    }

    /// <summary>The fixed position the camera stays at (the offset still added), or null to follow the game's again.</summary>
    public string? SetFixed(Vector3? position)
    {
        if (Flight != null)
            return NotForFree;
        if (position is { } at && !CameraMaths.Finite(at))
            return NotFinite;
        if (Problem is { } why)
            return why;
        Setup = Setup with { Fixed = position };
        Sync();
        return null;
    }

    /// <summary>Fixes the camera where it is <paramref name="shown"/> now (the scene camera's position, the offset on it), so it doesn't move.</summary>
    public string? FixHere(Vector3 shown) => SetFixed(CameraMaths.FixedFrom(shown, Setup.Offset));

    /// <summary>
    /// Lifts the distance limits to <see cref="CameraMaths.WideDistance"/>, or puts the baseline's back, the distance brought inside them when
    /// it is outside (as Brio's and Ktisis's do).
    /// </summary>
    public string? SetDelimitDistance(bool on)
    {
        if (Flight != null)
            return NotForFree;
        if (Problem is { } why)
            return why;
        if (on == Setup.DelimitDistance)
            return null;
        if (on)
        {
            if (Write(CameraFields.MinDistance | CameraFields.MaxDistance,
                    now => now with { MinDistance = CameraMaths.WideDistance.X, MaxDistance = CameraMaths.WideDistance.Y }) is { } refused)
                return refused;
        }
        else
        {
            baseline.PutBack(CameraFields.MinDistance | CameraFields.MaxDistance);
            ClampDistance();
        }
        Setup = Setup with { DelimitDistance = on };
        return null;
    }

    /// <summary>
    /// Lifts the pitch limits to <see cref="CameraMaths.WidePitch"/>, held before each game update while on, or puts the baseline's back (the
    /// hook let go first), <c>DirV</c> brought inside them when it is outside.
    /// </summary>
    public string? SetDelimitPitch(bool on)
    {
        if (Flight != null)
            return NotForFree;
        if (Problem is { } why)
            return why;
        if (on == Setup.DelimitPitch)
            return null;
        if (on)
        {
            if (Write(CameraFields.DirVMin | CameraFields.DirVMax, now => now with { DirVMin = CameraMaths.WidePitch.X, DirVMax = CameraMaths.WidePitch.Y }) is { } refused)
                return refused;
            Setup = Setup with { DelimitPitch = true };
            Sync();
            return null;
        }
        Setup = Setup with { DelimitPitch = false };
        Sync();
        baseline.PutBack(CameraFields.DirVMin | CameraFields.DirVMax);
        ClampPitch();
        return null;
    }

    /// <summary>Camera collision on (the game's) or off (the collision hook holds the camera at the distance it wants).</summary>
    public string? SetCollision(bool on)
    {
        if (Flight != null)
            return NotForFree;
        if (Problem is { } why)
            return why;
        if (on != Setup.NoCollision)
            return null;
        // The detour writes the collide distances: touched here, so the restore covers them.
        if (!on && !baseline.Touch(CameraFields.Collide))
            return OtherCamera;
        Setup = Setup with { NoCollision = !on };
        Sync();
        return null;
    }

    /// <summary>
    /// The actor the camera orbits in place of the game's target (the orbit hook), or null for the game's own. The caller picks a tracked
    /// actor; the hook checks it is still there on every call. Dropping it writes nothing, so it is taken even when nothing can be set.
    /// </summary>
    public string? SetOrbit(ActorId? actor)
    {
        if (actor != null && Flight != null)
            return NotForFree;
        if (actor != null && Problem is { } why)
            return why;
        if (actor == Setup.Orbit)
            return null;
        Setup = Setup with { Orbit = actor };
        Sync();
        return null;
    }

    /// <summary>
    /// The bones the camera aims at or follows (the update hook, after the game's update), or null for none. Refused while a free camera flies,
    /// which flies from its own position. The caller picks a tracked actor; the hook checks it is still there on every call. Dropping it writes
    /// nothing, so it is taken even when nothing can be set.
    /// </summary>
    public string? SetTracking(CameraTrack? track)
    {
        if (track != null && Flight != null)
            return NotForFree;
        if (track != null && CameraTrack.Problem(track.Mode, track.Bones) is { } bad)
            return $"Can't track those bones: {bad}.";
        if (track != null && Problem is { } why)
            return why;
        if (track == Setup.Track)
            return null;
        Setup = Setup with { Track = track is null ? null : track with { Bones = [.. track.Bones] } };
        Sync();
        return null;
    }

    /// <summary>
    /// The orthographic view on, showing <paramref name="height"/> metres from top to bottom (held inside <see cref="CameraOrtho"/>'s range), or
    /// without one the height the view shows now (<see cref="CameraOrtho.Start"/>), so the framing doesn't jump; on already, no height keeps
    /// its own. Written at once, touched first, and held by the update hook after the game's update. Off: the hook let go first, then the two
    /// fields put back as the baseline holds them, only when we had written them, so another plugin's ortho isn't fought. Refused while a free
    /// camera flies.
    /// </summary>
    public string? SetOrtho(bool on, float? height = null)
    {
        if (on && Flight != null)
            return NotForFree;
        if (height is { } given && !float.IsFinite(given))
            return NotFinite;
        if (Problem is { } why)
            return why;
        if (!on)
        {
            if (!Setup.Ortho)
                return null;
            Setup = Setup with { Ortho = false, OrthoHeight = 0 };
            Sync();
            baseline.PutBack(CameraFields.Ortho);
            return null;
        }
        if (height == null && Setup.Ortho)
            return null;
        if (game.Read(game.ActiveCamera) is not { } now)
            return Unreadable;
        var target = CameraOrtho.Clamp(height ?? CameraOrtho.Start(now.Distance, now.FoV + now.Zoom));
        if (Setup.Ortho && Setup.OrthoHeight == target)
            return null;
        if (Write(CameraFields.Ortho, values => values with { IsOrtho = true, OrthoHeight = target }) is { } refused)
            return refused;
        Setup = Setup with { Ortho = true, OrthoHeight = target };
        Sync();
        return null;
    }

    /// <summary>Puts one property back as GPose began with it: the baseline's field, or the setting off. A free camera's FoV, roll and portrait only.</summary>
    public string? Reset(CameraProperty property) => Flight != null ? property switch
    {
        CameraProperty.Zoom => PutBack(CameraFields.Zoom),
        CameraProperty.Roll => SetRoll(0),
        CameraProperty.Portrait => SetPortrait(false),
        CameraProperty.Orbit or CameraProperty.Tracking => Problem,
        _ => NotForFree,
    } : property switch
    {
        CameraProperty.Angle => PutBack(CameraFields.DirH | CameraFields.DirV),
        CameraProperty.Pan => PutBack(CameraFields.Pan),
        CameraProperty.Distance => PutBack(CameraFields.Distance),
        CameraProperty.Zoom => PutBack(CameraFields.Zoom),
        // In portrait the baseline's roll keeps the quarter turn.
        CameraProperty.Roll => Setup.Portrait && baseline.Values is { } found ? SetRoll(found.Roll) : PutBack(CameraFields.Roll),
        CameraProperty.Portrait => SetPortrait(false),
        CameraProperty.Offset => SetOffset(Vector3.Zero),
        CameraProperty.Fixed => SetFixed(null),
        CameraProperty.DelimitDistance => SetDelimitDistance(false),
        CameraProperty.DelimitPitch => SetDelimitPitch(false),
        CameraProperty.Collision => SetCollision(true),
        CameraProperty.Orbit => Problem ?? SetOrbit(null),
        CameraProperty.Tracking => Problem ?? SetTracking(null),
        CameraProperty.Ortho => SetOrtho(false),
        _ => throw new ArgumentOutOfRangeException(nameof(property)),
    };

    /// <summary>
    /// Everything back as GPose began with it (<see cref="ToDefault"/>); while a free camera flies, its FoV, roll and portrait back, and it goes on
    /// flying.
    /// </summary>
    public string? ResetAll()
    {
        if (Flight == null)
            return ToDefault();
        if (Problem is { } why)
            return why;
        SetRoll(0);
        SetPortrait(false);
        return PutBack(CameraFields.Zoom);
    }

    /// <summary>
    /// The default camera: everything back as GPose began with it, a free camera landed, the settings off (the hooks let go first) and every
    /// touched field put back.
    /// </summary>
    public string? ToDefault()
    {
        if (Problem is { } why)
            return why;
        Setup = default;
        Flight = null;
        Placement = null;
        Sync();
        baseline.PutBack(CameraFields.All);
        ClampDistance();
        ClampPitch();
        return null;
    }

    /// <summary>
    /// A camera switch: the camera as <paramref name="setup"/> and <paramref name="view"/> have it, with nothing left of the camera before.
    /// Every touched field goes back to the baseline's first (so a limit the target doesn't lift is the one GPose began with, never one taken
    /// while lifted: Brio's leak); then the target's lifted limits, its view held inside the limits it now has (the roll with portrait's
    /// quarter turn on it), its collide distances touched when its collision is off, and one plan for the hooks. One write after the put-back.
    /// Its tracking is made anew, Follow keeping <paramref name="trackRest"/> (the offset the camera had when it was left; null takes a new one).
    /// An orthographic target writes its height with the rest (held inside the slider's range); a perspective one leaves the put-back's.
    /// </summary>
    public string? Load(CameraSetup setup, CameraView view, Vector3? trackRest = null)
    {
        if (!view.Finite || !CameraMaths.Finite(setup.Offset) || setup.Fixed is { } at && !CameraMaths.Finite(at) || setup.Ortho && !float.IsFinite(setup.OrthoHeight))
            return NotFinite;
        if (Problem is { } why)
            return why;
        var camera = game.ActiveCamera;
        if (game.Read(camera) is null)
            return Unreadable;
        baseline.PutBack(CameraFields.All);
        if (game.Read(camera) is not { } now)
            return Unreadable;
        var fields = CameraFields.DirH | CameraFields.DirV | CameraFields.Pan | CameraFields.Distance | CameraFields.Zoom | CameraFields.Roll |
                     (setup.DelimitDistance ? CameraFields.MinDistance | CameraFields.MaxDistance : CameraFields.None) |
                     (setup.DelimitPitch ? CameraFields.DirVMin | CameraFields.DirVMax : CameraFields.None) |
                     (setup.Ortho ? CameraFields.Ortho : CameraFields.None);
        setup = setup with { OrthoHeight = setup.Ortho ? CameraOrtho.Clamp(setup.OrthoHeight) : 0 };
        // The detour writes the collide distances while collision is off: touched here, so the restore covers them.
        if (!baseline.Touch(fields | (setup.NoCollision ? CameraFields.Collide : CameraFields.None)))
            return OtherCamera;
        var limits = now with
        {
            MinDistance = setup.DelimitDistance ? CameraMaths.WideDistance.X : now.MinDistance,
            MaxDistance = setup.DelimitDistance ? CameraMaths.WideDistance.Y : now.MaxDistance,
            DirVMin = setup.DelimitPitch ? CameraMaths.WidePitch.X : now.DirVMin,
            DirVMax = setup.DelimitPitch ? CameraMaths.WidePitch.Y : now.DirVMax,
        };
        var (zoomMin, zoomMax) = CameraMaths.ZoomRange(now.FoV);
        game.Write(camera, limits with
        {
            DirH = CameraMaths.Wrap(view.Angle.X),
            DirV = CameraMaths.Clamp(view.Angle.Y, limits.DirVMin, limits.DirVMax),
            Pan = new Vector2(CameraMaths.Wrap(view.Pan.X), CameraMaths.Wrap(view.Pan.Y)),
            Distance = CameraMaths.Clamp(view.Distance, limits.MinDistance, limits.MaxDistance),
            Zoom = CameraMaths.Clamp(view.Zoom, zoomMin, zoomMax),
            Roll = CameraMaths.GameRoll(view.Roll, setup.Portrait),
            IsOrtho = setup.Ortho || now.IsOrtho,
            OrthoHeight = setup.Ortho ? setup.OrthoHeight : now.OrthoHeight,
        }, fields);
        Setup = setup;
        Flight = null;
        Placement = null;
        Sync(true, trackRest);
        return null;
    }

    /// <summary>
    /// A switch to a free camera: every touched field back to the baseline's first, as <see cref="Load"/> does; then the fields the flight writes
    /// each frame touched (the angles the game turns under it, the distance it holds and the pitch limits it widens), the FoV offset and the held
    /// distance written, the setup only portrait, and a <see cref="FreeFlight"/> from <paramref name="state"/> with <paramref name="view"/>'s roll
    /// handed to the update hook. Refused while the hook can't run it (<see cref="ICameraSwitches.FlightProblem"/>).
    /// </summary>
    public string? Fly(CameraSetup setup, CameraView view, FreeState state, bool locked = false)
    {
        if (!view.Finite || !FreeCameraMotion.Finite(state.Pose))
            return NotFinite;
        if (Problem is { } why)
            return why;
        if (switches.FlightProblem is { } blocked)
            return blocked;
        var camera = game.ActiveCamera;
        if (game.Read(camera) is null)
            return Unreadable;
        baseline.PutBack(CameraFields.All);
        if (game.Read(camera) is not { } now)
            return Unreadable;
        const CameraFields fields = CameraFields.DirH | CameraFields.DirV | CameraFields.Distance | CameraFields.InterpDistance | CameraFields.DirVMin |
                                    CameraFields.DirVMax | CameraFields.Zoom;
        if (!baseline.Touch(fields))
            return OtherCamera;
        var flight = new FreeFlight(camera, state, view.Roll, setup.Portrait, now) { Locked = locked };
        var (zoomMin, zoomMax) = CameraMaths.ZoomRange(now.FoV);
        game.Write(camera, now with { Zoom = CameraMaths.Clamp(view.Zoom, zoomMin, zoomMax), Distance = flight.Held, InterpDistance = flight.Held },
            CameraFields.Zoom | CameraFields.Distance | CameraFields.InterpDistance);
        Setup = new CameraSetup { Portrait = setup.Portrait };
        Flight = flight;
        Placement = null;
        Sync();
        return null;
    }

    /// <summary>
    /// Starts settling the game camera just loaded (<see cref="Load"/>) at <paramref name="pose"/>, a flown game camera's return: a
    /// <see cref="CameraPlacement"/> in the plan, whose offset the update hook uses in place of the setup's, with the tracking held off until
    /// <see cref="SettlePlacement"/> (Aim's look is left to it, so only the position is placed). The distance the game eases toward is written
    /// as the distance first, so the zoom doesn't ease from the put-back's under the placement. Refused while a free camera flies.
    /// </summary>
    public string? StartPlacement(FreePose pose)
    {
        if (Flight != null)
            return NotForFree;
        if (!FreeCameraMotion.Finite(pose))
            return NotFinite;
        if (Write(CameraFields.InterpDistance, now => now with { InterpDistance = now.Distance }) is { } why)
            return why;
        Placement = new CameraPlacement(baseline.Address, pose, Setup.Offset, Setup.Track?.Mode == CameraTrackMode.Aim);
        Sync();
        return null;
    }

    /// <summary>
    /// A placement that is done folded into the setup: its offset the setup's, the placement dropped and the tracking made anew (Follow takes a
    /// new rest). False while none is done.
    /// </summary>
    public bool SettlePlacement()
    {
        if (Placement is not { Done: true } done)
            return false;
        Placement = null;
        Setup = Setup with { Offset = done.Offset };
        Sync(true);
        return true;
    }

    /// <summary>The free camera's pose (position, yaw and pitch), the pitch held short of straight up or down.</summary>
    public string? SetFreePose(FreePose pose) => FreeChange(flight => FreeCameraMotion.Finite(pose) ? Set(() => flight.Pose = pose) : NotFinite);

    /// <summary>The free camera's speed in metres a second, held inside its limits.</summary>
    public string? SetFreeSpeed(float speed) => FreeChange(flight => float.IsFinite(speed) ? Set(() => flight.Speed = speed) : NotFinite);

    /// <summary>Move2D: forward keeps level.</summary>
    public string? SetMove2D(bool on) => FreeChange(flight => Set(() => flight.Move2D = on));

    /// <summary>Whether the keys move the free camera.</summary>
    public string? SetFreeMoves(bool on) => FreeChange(flight => Set(() => flight.Moves = on));

    private string? FreeChange(Func<FreeFlight, string?> change) => Flight is not { } flight ? NotFlying : Problem ?? change(flight);

    private static string? Set(Action change)
    {
        change();
        return null;
    }

    /// <summary>
    /// A cutscene starts playing over the camera: <paramref name="view"/> handed to the scene view hook through the plan. Refused while one
    /// plays, while a free camera flies, while a flown game camera settles back (<see cref="Placement"/>), while the hooks can't play one
    /// (<see cref="ICameraSwitches.CutsceneProblem"/>) and while the camera can't be written. Nothing is written yet.
    /// </summary>
    public string? StartCutscene(CutsceneView view)
    {
        if (cutscene != null)
            return CutscenePlaying;
        if (BaseProblem is { } why)
            return why;
        if (Flight != null)
            return CutsceneForFree;
        if (Placement != null)
            return CutsceneSettling;
        if (switches.CutsceneProblem is { } blocked)
            return blocked;
        if (game.Read(game.ActiveCamera) is null)
            return Unreadable;
        cutscene = view;
        zoomBefore = null;
        Sync();
        return null;
    }

    /// <summary>
    /// One frame of the cutscene: its view handed to the scene view hook and, with <paramref name="fov"/>, the camera's FoV offset set so the
    /// camera's FoV plus it is the keyframe's (<see cref="CutsceneMaths.Zoom"/>, held inside <see cref="CameraMaths.ZoomRange"/>), touched in the
    /// baseline first; without, an offset the cutscene wrote is put back. Why not (nothing plays, the camera changed), or null.
    /// </summary>
    public string? CutsceneFrame(CutsceneFrame frame, float? fov)
    {
        if (cutscene is not { } view)
            return CutscenePlayer.NotPlaying;
        if (BaseProblem is { } why)
            return why;
        var camera = game.ActiveCamera;
        if (game.Read(camera) is not { } now)
            return Unreadable;
        if (fov is { } wanted && float.IsFinite(wanted))
        {
            var touched = (baseline.Touched & CameraFields.Zoom) != 0;
            if (!baseline.Touch(CameraFields.Zoom))
                return OtherCamera;
            zoomBefore ??= (now.Zoom, touched);
            var (min, max) = CameraMaths.ZoomRange(now.FoV);
            var zoom = CameraMaths.Clamp(CutsceneMaths.Zoom(wanted, now.FoV), min, max);
            if (zoom != now.Zoom)
                game.Write(camera, now with { Zoom = zoom }, CameraFields.Zoom);
        }
        else
            ZoomBack();
        view.Publish(frame);
        return null;
    }

    /// <summary>
    /// The cutscene ends: the hook let go first, so the game's own view shows from the next frame; with <paramref name="restore"/> (a stop) the
    /// FoV offset back as the cutscene found it (the baseline's own put back when nothing else had touched it). Without (GPose end, unload, a
    /// camera that changed), nothing is written: the baseline's restore covers the touched offset.
    /// </summary>
    public void EndCutscene(bool restore)
    {
        if (cutscene == null)
            return;
        cutscene = null;
        Sync();
        if (restore)
            ZoomBack();
        zoomBefore = null;
    }

    /// <summary>
    /// The FoV offset as the cutscene found it, while the camera can be written; nothing when the cutscene wrote none. Untouched again when it
    /// was untouched then and is the baseline's.
    /// </summary>
    private void ZoomBack()
    {
        if (zoomBefore is not { } before || BaseProblem != null)
            return;
        zoomBefore = null;
        if (!before.Touched && baseline.Values?.Zoom == before.Zoom)
            baseline.PutBack(CameraFields.Zoom);
        else if (game.Read(game.ActiveCamera) is { } now && baseline.Touch(CameraFields.Zoom))
            game.Write(game.ActiveCamera, now with { Zoom = before.Zoom }, CameraFields.Zoom);
    }

    /// <summary>
    /// GPose ends or the plugin unloads: a cutscene and the settings dropped, a free camera landed and the hooks let go, with no write to the
    /// fields; a distance or <c>DirV</c> left outside the baseline's limits while they were lifted is touched, so the restore that follows puts it
    /// back too.
    /// </summary>
    public void Clear()
    {
        cutscene = null;
        zoomBefore = null;
        Setup = default;
        Flight = null;
        Placement = null;
        Sync();
        if (Problem != null || baseline.Values is not { } found || game.Read(game.ActiveCamera) is not { } now)
            return;
        if ((baseline.Touched & (CameraFields.MinDistance | CameraFields.MaxDistance)) != 0 && Outside(now.Distance, found.MinDistance, found.MaxDistance))
            baseline.Touch(CameraFields.Distance);
        if ((baseline.Touched & (CameraFields.DirVMin | CameraFields.DirVMax)) != 0 && Outside(now.DirV, found.DirVMin, found.DirVMax))
            baseline.Touch(CameraFields.DirV);
    }

    /// <summary>The camera's fields written: touched first, then only <paramref name="fields"/> of the changed values. Why not, or null.</summary>
    private string? Write(CameraFields fields, Func<CameraValues, CameraValues> change)
    {
        if (Problem is { } why)
            return why;
        var camera = game.ActiveCamera;
        if (game.Read(camera) is not { } now)
            return Unreadable;
        if (!baseline.Touch(fields))
            return OtherCamera;
        game.Write(camera, change(now), fields);
        return null;
    }

    private string? PutBack(CameraFields fields)
    {
        if (Problem is { } why)
            return why;
        baseline.PutBack(fields);
        return null;
    }

    /// <summary>The distance brought inside the camera's distance limits, written only when outside.</summary>
    private void ClampDistance()
    {
        if (Live is { } now && Outside(now.Distance, now.MinDistance, now.MaxDistance))
            Write(CameraFields.Distance, values => values with { Distance = CameraMaths.Clamp(values.Distance, values.MinDistance, values.MaxDistance) });
    }

    /// <summary><c>DirV</c> brought inside the camera's pitch limits, written only when outside.</summary>
    private void ClampPitch()
    {
        if (Live is { } now && Outside(now.DirV, now.DirVMin, now.DirVMax))
            Write(CameraFields.DirV, values => values with { DirV = CameraMaths.Clamp(values.DirV, values.DirVMin, values.DirVMax) });
    }

    private static bool Outside(float value, float a, float b) => CameraMaths.Clamp(value, a, b) != value;

    /// <summary>
    /// The hooks get the plan of the setup now: the baseline's camera, the offset, the fixed position, the held pitch limits, collision, the
    /// orbit, the free camera, the cutscene, the orthographic height, the tracking (Aim or Follow on a game camera; the same one kept while nothing about it changed, and
    /// made anew with <paramref name="rest"/> for a camera switch, <paramref name="fresh"/>; a new one sampled at once; none while a placement
    /// settles) and the placement. A free camera the plan no longer has lands once the hooks have let it go.
    /// </summary>
    private void Sync(bool fresh = false, Vector3? rest = null)
    {
        var landed = Plan.Flight;
        var camera = baseline.Taken ? baseline.Address : 0;
        // A free camera's setup holds no tracking (Fly drops it, SetTracking refuses it).
        var track = camera != 0 && Placement == null && Setup.Track is { Mode: not CameraTrackMode.None } wanted ? wanted : null;
        if (track == null)
            tracking = null;
        else if (fresh || tracking == null || tracking.Camera != camera || tracking.Track != track)
        {
            tracking = new CameraTracking(camera, track, rest);
            if (bones != null)
                tracking.Sample(bones);
        }
        Plan = new CameraPlan(camera, Setup.Offset, Setup.Fixed, Setup.DelimitPitch ? CameraMaths.WidePitch : null, Setup.NoCollision,
            Setup.Orbit, Flight, cutscene, tracking, camera != 0 && Setup.Ortho ? Setup.OrthoHeight : null, Placement);
        switches.Apply(Plan);
        if (landed != null && landed != Flight)
            landed.Land(game);
    }
}
