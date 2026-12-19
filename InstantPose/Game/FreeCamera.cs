using System.Numerics;

namespace InstantPose.Game;

/// <summary>Where a free camera is: its spot in the world and which way it looks, as yaw and pitch in radians.</summary>
internal readonly record struct FreePose(Vector3 Position, float Yaw, float Pitch);

/// <summary>One frame's moving keys: each axis -1 to 1 by the keys held (on the screen's axes), and whether it goes fast or slow.</summary>
internal readonly record struct FreeInput(float Forward, float Right, float Up, bool Fast = false, bool Slow = false);

/// <summary>A free camera's saved state beyond its view: its pose, speed in metres a second, Move2D, and whether the keys move it.</summary>
internal readonly record struct FreeState(FreePose Pose, float Speed, bool Move2D, bool Moves);

/// <summary>
/// The free camera's motion, without the game: Instant Edit's (<c>Ui/Timeline/FreeCameraMotion.cs</c>): yaw 0 looks along +Z, Y is up and the
/// screen's right is forward × up, as the game's camera has it; speed in metres a second times the frame's seconds; the game's own turn
/// (<c>DirH</c>, <c>DirV</c>) turns it. On top, Brio's free camera model (<c>Game/Camera/VirtualCameraManager.cs</c>, lines 308 to 453, GPL-3.0):
/// Move2D (forward keeps level), a slow key, roll, and portrait's quarter turn with the input turned with it, and Brio's flip of the keys past 90
/// degrees of roll (<c>FlipKeyBindsPastNinety</c>). Roll is by the up vector written with the view (p5-map open check 7; the fallback is Brio's
/// view matrix written in the scene view hook, not built). No game access: the offline tests compile this file.
/// </summary>
internal static class FreeCameraMotion
{
    public const float DefaultSpeed = 1.5f;
    public const float MinSpeed = 0.1f;
    public const float MaxSpeed = 50f;

    /// <summary>The faster key's speed-up (Instant Edit's Shift), the slower key's slow-down (Ktisis's slow multiplier) and a wheel notch's step.</summary>
    public const float FastFactor = 4f;
    public const float SlowFactor = 0.25f;
    public const float WheelStep = 1.25f;

    /// <summary>Room the game's zoom keeps above its nearest while flying: more than one wheel notch, so the wheel never reaches first person.</summary>
    public const float ZoomRoom = 3f;

    /// <summary>Room the game's <c>DirV</c> has either side of its centre while it turns the free camera's yaw (portrait): more than a frame's turn.</summary>
    public const float TurnRoom = 1f;

    /// <summary>
    /// Which way the free camera's roll turns the picture against the game camera's own <c>Roll</c> field: 1 or -1. Measured in game 2026-12-19:
    /// the up vector rolled by +r renders as the game's <c>Roll</c> of -r, so -1 keeps a camera's roll when it flies (with 1, 88.6° flew as
    /// -88.6°). The keys and the turn follow.
    /// </summary>
    public const float RollSign = -1f;

    /// <summary>Short of straight up or down, where the look-at would line up with the up vector; the game's camera turns this far too.</summary>
    public static readonly float MaxPitch = 89 * MathF.PI / 180;

    /// <summary>The pose of a camera at <paramref name="position"/> looking at <paramref name="lookAt"/>; level along +Z when they meet.</summary>
    public static FreePose From(Vector3 position, Vector3 lookAt)
    {
        var direction = lookAt - position;
        if (!(direction.LengthSquared() > 1e-12f))
            return new FreePose(position, 0, 0);
        direction = Vector3.Normalize(direction);
        var pitch = Math.Clamp(MathF.Asin(Math.Clamp(direction.Y, -1, 1)), -MaxPitch, MaxPitch);
        return new FreePose(position, MathF.Atan2(direction.X, direction.Z), pitch);
    }

    public static bool Finite(FreePose pose) => CameraMaths.Finite(pose.Position) && float.IsFinite(pose.Yaw) && float.IsFinite(pose.Pitch);

    /// <summary>The pose with its yaw wrapped and its pitch held short of straight up or down.</summary>
    public static FreePose Held(FreePose pose) => pose with { Yaw = CameraMaths.Wrap(pose.Yaw), Pitch = Math.Clamp(pose.Pitch, -MaxPitch, MaxPitch) };

    /// <summary>The direction the pose looks in, one metre long.</summary>
    public static Vector3 Forward(FreePose pose) =>
        new(MathF.Sin(pose.Yaw) * MathF.Cos(pose.Pitch), MathF.Sin(pose.Pitch), MathF.Cos(pose.Yaw) * MathF.Cos(pose.Pitch));

    /// <summary>The direction the pose looks in, level.</summary>
    public static Vector3 Level(FreePose pose) => new(MathF.Sin(pose.Yaw), 0, MathF.Cos(pose.Yaw));

    /// <summary>The screen's right in the world, level, with no roll.</summary>
    public static Vector3 Right(FreePose pose) => new(-MathF.Cos(pose.Yaw), 0, MathF.Sin(pose.Yaw));

    /// <summary>The screen's up in the world with no roll, square to where the pose looks and to its level right.</summary>
    public static Vector3 Up(FreePose pose) => Vector3.Cross(Right(pose), Forward(pose));

    /// <summary>
    /// The screen's up with the picture turned by <paramref name="roll"/> about the view: <c>up cos r - right sin r</c>, so the screen's right
    /// (forward × up) becomes <c>right cos r + up sin r</c>.
    /// </summary>
    public static Vector3 Up(FreePose pose, float roll) => Up(pose) * MathF.Cos(roll) - Right(pose) * MathF.Sin(roll);

    /// <summary>The point the game's camera looks at: a metre ahead.</summary>
    public static Vector3 LookAt(FreePose pose) => pose.Position + Forward(pose);

    /// <summary>The picture's roll for the user's <paramref name="roll"/> with portrait's quarter turn on it.</summary>
    public static float ViewRoll(float roll, bool portrait) => RollSign * (roll + (portrait ? CameraMaths.Quarter : 0));

    /// <summary>
    /// The quarter turns (0 to 3) the keys and the game's turn are turned by, so they move the picture as it shows: one for portrait, and a half
    /// turn more with Brio's flip on and the user's roll past 90 degrees either way.
    /// </summary>
    public static int Quarters(bool portrait, bool flip, float roll)
    {
        var turns = (portrait ? 1 : 0) + (flip && MathF.Abs(CameraMaths.Wrap(roll)) > CameraMaths.Quarter ? 2 : 0);
        return (RollSign < 0 ? 4 - turns : turns) & 3;
    }

    /// <summary>The screen vector (<paramref name="x"/> right, <paramref name="y"/> up) of a picture turned by <paramref name="quarters"/>, on the unturned screen.</summary>
    public static (float X, float Y) Rotate(float x, float y, int quarters) => (quarters & 3) switch
    {
        1 => (-y, x),
        2 => (-x, -y),
        3 => (y, -x),
        _ => (x, y),
    };

    /// <summary>
    /// The pose turned as the game's camera turned this frame (its <c>DirH</c> by <paramref name="dirH"/>, wrapped, and <c>DirV</c> by
    /// <paramref name="dirV"/>: they turn the view the same way, Instant Edit's), the turn first turned by <paramref name="quarters"/> so a drag
    /// moves the picture as it shows; the pitch stays short of straight up or down.
    /// </summary>
    public static FreePose Turn(FreePose pose, float dirH, float dirV, int quarters = 0)
    {
        if (!float.IsFinite(dirH) || !float.IsFinite(dirV))
            return pose;
        // A yaw turns the look toward the screen's left, a pitch toward its up.
        var (x, y) = Rotate(-CameraMaths.Wrap(dirH), dirV, quarters);
        return pose with
        {
            Yaw = CameraMaths.Wrap(pose.Yaw - x),
            Pitch = Math.Clamp(pose.Pitch + y, -MaxPitch, MaxPitch),
        };
    }

    /// <summary>
    /// The game camera's <c>DirV</c> limits for the next frame (Instant Edit's <c>GameLimits</c>): where its <c>DirV</c> (now
    /// <paramref name="dirV"/>) reaches the free camera's pitch limits from <paramref name="pitch"/>, so the game's turn and the free camera's
    /// never part at a limit. With a half turn its <c>DirV</c> pitches the other way, so the limits swap round; with a quarter turn it yaws, and
    /// gets <see cref="TurnRoom"/> either side (the caller centres it each frame).
    /// </summary>
    public static (float Min, float Max) GameLimits(float dirV, float pitch, int quarters = 0) => (quarters & 3) switch
    {
        0 => (dirV - (MaxPitch + pitch), dirV + (MaxPitch - pitch)),
        2 => (dirV - (MaxPitch - pitch), dirV + (MaxPitch + pitch)),
        _ => (dirV - TurnRoom, dirV + TurnRoom),
    };

    /// <summary>
    /// The pose after <paramref name="seconds"/> of <paramref name="input"/> at <paramref name="speed"/> metres a second: forward where it looks
    /// (level with <paramref name="move2D"/>), right along its level right, up straight up, the screen's axes first turned by
    /// <paramref name="quarters"/>; diagonals no faster.
    /// </summary>
    public static FreePose Step(FreePose pose, FreeInput input, float speed, float seconds, bool move2D = false, int quarters = 0)
    {
        if (!float.IsFinite(input.Forward) || !float.IsFinite(input.Right) || !float.IsFinite(input.Up) || !float.IsFinite(speed) || !float.IsFinite(seconds))
            return pose;
        var (right, up) = Rotate(input.Right, input.Up, quarters);
        var move = (move2D ? Level(pose) : Forward(pose)) * input.Forward + Right(pose) * right + Vector3.UnitY * up;
        if (move.LengthSquared() > 1)
            move = Vector3.Normalize(move);
        var distance = ClampSpeed(speed) * (input.Fast ? FastFactor : 1) * (input.Slow ? SlowFactor : 1) * Math.Max(0, seconds);
        return pose with { Position = pose.Position + move * distance };
    }

    /// <summary>A speed held between the limits; the default for one that isn't finite.</summary>
    public static float ClampSpeed(float speed) => float.IsFinite(speed) ? Math.Clamp(speed, MinSpeed, MaxSpeed) : DefaultSpeed;

    /// <summary>The speed after <paramref name="notches"/> wheel notches (up is faster), kept between the limits.</summary>
    public static float Speed(float speed, float notches) =>
        notches == 0 || !float.IsFinite(notches) ? speed : ClampSpeed(ClampSpeed(speed) * MathF.Pow(WheelStep, notches));

    /// <summary>The distance the game's zoom is held at while flying (Instant Edit's): at least <see cref="ZoomRoom"/> above its nearest, inside its limits.</summary>
    public static float HeldDistance(float distance, float min, float max) => Math.Min(Math.Max(distance, min + ZoomRoom), Math.Max(max, min));
}

/// <summary>
/// One free camera flying the game's camera (Instant Edit's <c>Ui/Timeline/FreeCamera.cs</c>, <c>Detour</c> and <c>Tick</c>, without its input
/// hooks): the camera update hook calls <see cref="Before"/> and <see cref="After"/> around the game's update, and they do anything only for the
/// camera flown while it is the active one. Before the update, the game's own view from its last update goes back (so it never works from the
/// free camera's), its zoom is held (so the wheel never reaches first person) and its pitch limits follow the pose. After it, that frame's turn
/// of the game's angles turns the pose, the zoom is held again and the free camera's position, look-at and up are written into the scene camera.
/// The keys move it on the framework tick (<see cref="Step"/>). <see cref="Land"/> puts the game's own view back when it stops. The game camera's
/// fields it writes are touched in the baseline by <see cref="CameraControl.Fly"/> first. No game access: the offline tests compile this file.
/// Framework thread only (the camera update runs there, as Instant Edit's free camera takes it).
/// </summary>
internal sealed class FreeFlight
{
    private CameraScene? gameView;
    private int? zoomMode;
    private float lastDirH;
    private float lastDirV;
    private Vector2 pendingTurn;
    private FreePose pose;
    private float speed;

    public FreeFlight(nint camera, FreeState state, float roll, bool portrait, CameraValues now)
    {
        Camera = camera;
        pose = FreeCameraMotion.Held(state.Pose);
        speed = FreeCameraMotion.ClampSpeed(state.Speed);
        Move2D = state.Move2D;
        Moves = state.Moves;
        Roll = CameraMaths.Wrap(roll);
        Portrait = portrait;
        Held = FreeCameraMotion.HeldDistance(now.Distance, now.MinDistance, now.MaxDistance);
        lastDirH = now.DirH;
        lastDirV = now.DirV;
    }

    /// <summary>The game camera flown.</summary>
    public nint Camera { get; }

    public FreePose Pose { get => pose; set => pose = FreeCameraMotion.Finite(value) ? FreeCameraMotion.Held(value) : pose; }

    /// <summary>Metres a second.</summary>
    public float Speed { get => speed; set => speed = FreeCameraMotion.ClampSpeed(value); }

    public bool Move2D { get; set; }

    /// <summary>Whether the keys move it (Brio's movement switch); the game's turn turns it either way.</summary>
    public bool Moves { get; set; }

    /// <summary>The user's roll, portrait's quarter turn not in it.</summary>
    public float Roll { get; set; }

    public bool Portrait { get; set; }

    /// <summary>A locked camera neither moves nor turns.</summary>
    public bool Locked { get; set; }

    /// <summary>Brio's flip of the keys and the turn past 90 degrees of roll (a setting).</summary>
    public bool Flip { get; set; }

    /// <summary>The distance the game's zoom is held at.</summary>
    public float Held { get; }

    public int Quarters => FreeCameraMotion.Quarters(Portrait, Flip, Roll);

    public FreeState State => new(pose, speed, Move2D, Moves);

    /// <summary>The view written last (for the Bridge's probe) and how many times one was written.</summary>
    public CameraScene? Written { get; private set; }

    public long Writes { get; private set; }

    /// <summary>The camera flown, while it is the active one: the only camera this changes (the update's table is shared).</summary>
    private bool Ours(ICameraGame game, nint caller) => caller != 0 && caller == Camera && caller == game.ActiveCamera;

    /// <summary>Before the game's update of <paramref name="caller"/>: its own view back, its zoom held, its pitch limits for the pose.</summary>
    public void Before(ICameraGame game, nint caller)
    {
        if (!Ours(game, caller))
            return;
        if (gameView is { } view)
            game.WriteScene(Camera, view);
        if (game.Read(Camera) is not { } now)
            return;
        var quarters = Quarters;
        var fields = CameraFields.Distance | CameraFields.InterpDistance | CameraFields.DirVMin | CameraFields.DirVMax;
        var dirV = now.DirV;
        // DirV turns the yaw then, which has no limit: it starts each frame from the centre, so it never runs into one.
        if ((quarters & 1) == 1)
        {
            dirV = 0;
            lastDirV = 0;
            fields |= CameraFields.DirV;
        }
        var (min, max) = FreeCameraMotion.GameLimits(dirV, pose.Pitch, quarters);
        var next = now with { Distance = Held, InterpDistance = Held, DirV = dirV, DirVMin = min, DirVMax = max };
        // The Bridge's turn: the game's angles moved before its update, as its mouse turn moves them, inside the limits.
        if (pendingTurn != Vector2.Zero)
        {
            next = next with { DirH = CameraMaths.Wrap(now.DirH + pendingTurn.X), DirV = Math.Clamp(dirV + pendingTurn.Y, min, max) };
            fields |= CameraFields.DirH | CameraFields.DirV;
            pendingTurn = Vector2.Zero;
        }
        game.Write(Camera, next, fields);
    }

    /// <summary>After the game's update of <paramref name="caller"/>: its view kept, its turn taken, its zoom held, the free camera's view written.</summary>
    public void After(ICameraGame game, nint caller)
    {
        if (!Ours(game, caller))
            return;
        gameView = game.ReadScene(Camera);
        if (game.Read(Camera) is not { } now)
            return;
        var mode = game.ZoomMode(Camera);
        // The game switching between first and third person flips its angles: not a turn.
        if (zoomMode == null || zoomMode == mode)
        {
            if (!Locked)
                pose = FreeCameraMotion.Turn(pose, now.DirH - lastDirH, now.DirV - lastDirV, Quarters);
        }
        zoomMode = mode;
        lastDirH = now.DirH;
        lastDirV = now.DirV;
        game.Write(Camera, now with { Distance = Held, InterpDistance = Held }, CameraFields.Distance | CameraFields.InterpDistance);
        var written = new CameraScene(pose.Position, FreeCameraMotion.LookAt(pose), FreeCameraMotion.Up(pose, FreeCameraMotion.ViewRoll(Roll, Portrait)));
        game.WriteScene(Camera, written);
        Written = written;
        Writes++;
    }

    /// <summary>The keys' move for <paramref name="seconds"/> at <paramref name="metresPerSecond"/>; nothing while locked or with movement off.</summary>
    public void Step(FreeInput input, float metresPerSecond, float seconds)
    {
        if (!Locked && Moves)
            pose = FreeCameraMotion.Step(pose, input, metresPerSecond, seconds, Move2D, Quarters);
    }

    /// <summary>
    /// A turn of the game's angles (<c>DirH</c>, <c>DirV</c>) made before its next update, as its mouse turn makes it, so it reaches the free
    /// camera the same way (the Bridge's turn).
    /// </summary>
    public void Nudge(float dirH, float dirV)
    {
        if (float.IsFinite(dirH) && float.IsFinite(dirV))
            pendingTurn += new Vector2(dirH, dirV);
    }

    /// <summary>It stops: the game's own view from its last update goes back on the camera flown, while that is the active one.</summary>
    public void Land(ICameraGame game)
    {
        if (gameView is { } view && game.ActiveCamera == Camera)
            game.WriteScene(Camera, view);
        gameView = null;
    }
}
