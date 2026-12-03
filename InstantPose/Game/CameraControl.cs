using System.Numerics;

namespace InstantPose.Game;

/// <summary>A game camera property the Camera tab and the Bridge set and reset one at a time.</summary>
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
}

/// <summary>
/// What the user set on the game camera beyond its own fields: the position offset (Brio's) and fixed position (Ktisis's), the lifted
/// distance and pitch limits, collision off, and portrait (a quarter turn on the roll). The default is nothing set.
/// </summary>
internal readonly record struct CameraSetup(Vector3 Offset, Vector3? Fixed, bool DelimitDistance, bool DelimitPitch, bool NoCollision, bool Portrait);

/// <summary>
/// What the camera hooks' detours do, handed over whole so a detour reads one consistent plan: the camera they may change (the baseline's;
/// 0 for none), where to put it, the pitch limits to hold before the game's update, and collision off. Each hook is on only while its plan
/// needs it.
/// </summary>
internal sealed record CameraPlan(nint Camera, Vector3 Offset, Vector3? Fixed, Vector2? Pitch, bool NoCollision)
{
    public static readonly CameraPlan None = new(0, Vector3.Zero, null, null, false);

    /// <summary>The update hook: an offset, a fixed position or widened pitch limits.</summary>
    public bool NeedsUpdate => Camera != 0 && (Offset != Vector3.Zero || Fixed != null || Pitch != null);

    /// <summary>The collision hook: collision off.</summary>
    public bool NeedsCollision => Camera != 0 && NoCollision;

    /// <summary>Whether the update detour moves the camera.</summary>
    public bool Moves => Offset != Vector3.Zero || Fixed != null;
}

/// <summary>The camera hooks as the camera control drives them (<c>CameraHooks</c>). Framework thread only.</summary>
internal interface ICameraSwitches
{
    /// <summary>Hands the detours <paramref name="plan"/> and turns each hook on while the plan needs it, off otherwise.</summary>
    void Apply(CameraPlan plan);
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
/// leak, <c>VirtualCamera.cs</c> line 108). Collision off is the collision hook (Ktisis's <c>CameraModule.CameraCollideDetour</c>). Every
/// change hands the hooks a new <see cref="CameraPlan"/>, so each is on only while needed. No game access: the offline tests compile this file.
/// Framework thread only.
/// </summary>
internal sealed class CameraControl(ICameraGame game, CameraBaseline baseline, ICameraSwitches switches)
{
    public const string NoBaseline = "The camera can be changed in GPose only, once the game's camera is there.";
    public const string OtherCamera = "The active camera isn't the one GPose began with: Instant Pose leaves it alone.";
    public const string Unreadable = "The camera can't be read.";
    public const string NotFinite = "Give finite numbers.";

    public CameraSetup Setup { get; private set; }

    /// <summary>The plan last handed to the hooks.</summary>
    public CameraPlan Plan { get; private set; } = CameraPlan.None;

    /// <summary>Why nothing can be set now, or null.</summary>
    public string? Problem => !baseline.Taken ? NoBaseline : game.ActiveCamera != baseline.Address ? OtherCamera : null;

    /// <summary>The camera's values when it can be set; null otherwise.</summary>
    public CameraValues? Live => Problem == null ? game.Read(game.ActiveCamera) : null;

    /// <summary>Whether the property differs from the camera GPose began with by our doing: what a reset would undo.</summary>
    public bool Changed(CameraProperty property) => property switch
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
        _ => false,
    };

    /// <summary>Turns the camera: <c>DirH</c> wrapped, <c>DirV</c> held inside the camera's pitch limits.</summary>
    public string? SetAngle(Vector2 angle) => CameraMaths.Finite(angle)
        ? Write(CameraFields.DirH | CameraFields.DirV, now => now with { DirH = CameraMaths.Wrap(angle.X), DirV = CameraMaths.Clamp(angle.Y, now.DirVMin, now.DirVMax) })
        : NotFinite;

    public string? SetPan(Vector2 pan) => CameraMaths.Finite(pan)
        ? Write(CameraFields.Pan, now => now with { Pan = new Vector2(CameraMaths.Wrap(pan.X), CameraMaths.Wrap(pan.Y)) })
        : NotFinite;

    /// <summary>The distance from the target, held inside the camera's distance limits.</summary>
    public string? SetDistance(float distance) => CameraMaths.Finite(distance)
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

    /// <summary>The user's roll; portrait's quarter turn goes on top.</summary>
    public string? SetRoll(float roll) => CameraMaths.Finite(roll)
        ? Write(CameraFields.Roll, now => now with { Roll = CameraMaths.GameRoll(roll, Setup.Portrait) })
        : NotFinite;

    /// <summary>Portrait on or off: a quarter turn added to or taken off the roll, as Brio's toggle does.</summary>
    public string? SetPortrait(bool on)
    {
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

    /// <summary>Puts one property back as GPose began with it: the baseline's field, or the setting off.</summary>
    public string? Reset(CameraProperty property) => property switch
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
        _ => throw new ArgumentOutOfRangeException(nameof(property)),
    };

    /// <summary>Everything back as GPose began with it: the settings off (the hooks let go first) and every touched field put back.</summary>
    public string? ResetAll()
    {
        if (Problem is { } why)
            return why;
        Setup = default;
        Sync();
        baseline.PutBack(CameraFields.All);
        ClampDistance();
        ClampPitch();
        return null;
    }

    /// <summary>
    /// GPose ends or the plugin unloads: the settings dropped and the hooks let go, with no write; a distance or <c>DirV</c> left outside the
    /// baseline's limits while they were lifted is touched, so the restore that follows puts it back too.
    /// </summary>
    public void Clear()
    {
        Setup = default;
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

    /// <summary>The hooks get the plan of the setup now: the baseline's camera, the offset, the fixed position, the held pitch limits, collision.</summary>
    private void Sync()
    {
        Plan = new CameraPlan(baseline.Taken ? baseline.Address : 0, Setup.Offset, Setup.Fixed, Setup.DelimitPitch ? CameraMaths.WidePitch : null, Setup.NoCollision);
        switches.Apply(Plan);
    }
}
