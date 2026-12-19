using System.Numerics;

namespace InstantPose.Game;

/// <summary>
/// A flown game camera settling back as a game camera (<see cref="CameraList.Fly"/>'s return), as the camera update hook runs it from the plan
/// (<see cref="CameraPlan.Placement"/>). The game puts the camera on its orbit only in its update, and the pitch its view looks at differs from
/// <c>DirV</c> by a gap that varies (0.046 to 0.21 rad, measured), so no single write puts it at the pose: it settles by feedback over a few
/// updates. After each game update of the camera, while it is the active one and in place of the offset's move: the offset is the pose's
/// position less where the game put the camera (its fixed position, when set), and the camera and its look-at are moved by it at once, so the
/// position is the pose's from the first update, collision's pull-in included. Then the look the game gave it is measured as yaw and pitch
/// (<see cref="FreeCameraMotion.From"/>), and <c>DirH</c> and <c>DirV</c> turned by what it is off by for the next update (yaw follows
/// <c>DirH</c> and pitch <c>DirV</c>, as <see cref="FreeCameraMotion.Turn"/> has them), <c>DirV</c> held inside the camera's limits. Done on an
/// update that needed no turn (both off by less than <see cref="Settled"/>) and found the game's position still (the offset moved less than
/// <see cref="Still"/> since the update before: no easing of the distance or collision's pull-in under way), or after <see cref="MaxFrames"/>;
/// never on one that turned the angles, so the offset belongs to the angles kept. With Aim tracking, which owns the look, the angles aren't
/// turned and only the position has to be still. The offset is measured in the world's axes and kept in the camera's own too
/// (<see cref="Local"/>, turned by the angles the game had for that update, <see cref="CameraMaths.ToLocal"/>). <see cref="CameraList.Tick"/>
/// folds that into the camera's offset (<see cref="CameraControl.SettlePlacement"/>), once the camera can be set; until then each update moves
/// the camera by it as the setup's would, turned by the angles then. No game access: the offline tests compile this file. Framework thread only.
/// </summary>
/// <param name="camera">The camera placed: the baseline's.</param>
/// <param name="target">Where the camera goes: its position and the yaw and pitch it looks at.</param>
/// <param name="local">The setup's offset (the camera's own axes), which stands until the first update measures one.</param>
/// <param name="aims">Aim tracking is on: only the position is placed.</param>
internal sealed class CameraPlacement(nint camera, FreePose target, Vector3 local, bool aims)
{
    /// <summary>The updates it turns the angles for at most.</summary>
    public const int MaxFrames = 20;

    /// <summary>The framework ticks it waits for its updates at most, while the camera can be set (an update hook that stopped running).</summary>
    public const int MaxTicks = 120;

    /// <summary>Radians the look may be off by, in yaw and in pitch, for it to be done.</summary>
    public const float Settled = 1e-4f;

    /// <summary>Metres the offset may have moved since the update before for it to be done.</summary>
    public const float Still = 1e-4f;

    private int ticks;

    public nint Camera { get; } = camera;

    public FreePose Target { get; } = target;

    /// <summary>The offset that puts the camera at the target's position, in the world's axes, as of the last update; zero before the first.</summary>
    public Vector3 Offset { get; private set; }

    /// <summary>
    /// <see cref="Offset"/> in the camera's own axes, turned by the angles the game had for the last update measured (before any turn it wrote
    /// for the next): what the setup takes once it is done. The setup's until the first update.
    /// </summary>
    public Vector3 Local { get; private set; } = local;

    /// <summary>The updates measured so far.</summary>
    public int Frames { get; private set; }

    /// <summary>How far the look was off at the last update, in yaw and in pitch (radians).</summary>
    public float YawError { get; private set; }

    public float PitchError { get; private set; }

    /// <summary>How far the offset moved since the update before (metres): what the last turn of the angles moved the game's position by.</summary>
    public float Moved { get; private set; }

    /// <summary>The last turn wanted a <c>DirV</c> past the camera's pitch limits and was held at them.</summary>
    public bool Blocked { get; private set; }

    /// <summary>It stopped after <see cref="MaxTicks"/> with no update to settle by.</summary>
    public bool GaveUp { get; private set; }

    public bool Done { get; private set; }

    /// <summary>
    /// After the game's update of <paramref name="caller"/>: the camera put at the target's position, its look measured and its angles turned.
    /// Once done, until <see cref="CameraList.Tick"/> folds it into the setup, the camera only moved by <see cref="Local"/> turned by the angles
    /// now, as the setup's would; a fixed camera held at its fixed position moved by <see cref="Offset"/>, as its setup's will be.
    /// </summary>
    public void After(ICameraGame game, nint caller, Vector3? fixedAt)
    {
        if (caller == 0 || caller != Camera || caller != game.ActiveCamera || game.ReadScene(caller) is not { } scene || game.Read(caller) is not { } now)
            return;
        if (Done)
        {
            // A fixed camera settles at the fixed position moved by the world offset (the setup takes that as its fixed position).
            var (at, lookTo) = fixedAt is { } still
                ? CameraMaths.Place(scene.Position, scene.LookAt, Vector3.Zero, still + Offset, now.DirH, now.DirV)
                : CameraMaths.Place(scene.Position, scene.LookAt, Local, null, now.DirH, now.DirV);
            if (fixedAt == null)
                Offset = at - scene.Position;
            game.WriteScene(caller, scene with { Position = at, LookAt = lookTo });
            return;
        }
        Frames++;
        var offset = Target.Position - (fixedAt ?? scene.Position);
        Moved = Frames > 1 ? Vector3.Distance(offset, Offset) : 0;
        Offset = offset;
        Local = CameraMaths.ToLocal(offset, now.DirH, now.DirV);
        var placed = (fixedAt ?? scene.Position) + offset;
        game.WriteScene(caller, scene with { Position = placed, LookAt = scene.LookAt + (placed - scene.Position) });
        var settled = aims;
        if (!aims)
        {
            var look = FreeCameraMotion.From(scene.Position, scene.LookAt);
            YawError = CameraMaths.Wrap(Target.Yaw - look.Yaw);
            PitchError = Target.Pitch - look.Pitch;
            settled = MathF.Abs(YawError) < Settled && MathF.Abs(PitchError) < Settled;
        }
        if (settled)
            Blocked = false;
        if (settled && Frames > 1 && Moved < Still || Frames >= MaxFrames)
        {
            Done = true;
            return;
        }
        // No turn needed: the next update looks again, once the game's position has stopped moving.
        if (settled)
            return;
        var dirV = now.DirV + PitchError;
        var held = CameraMaths.Clamp(dirV, now.DirVMin, now.DirVMax);
        Blocked = held != dirV;
        game.Write(caller, now with { DirH = CameraMaths.Wrap(now.DirH + YawError), DirV = held }, CameraFields.DirH | CameraFields.DirV);
    }

    /// <summary>One framework tick waited while the camera can be set; after <see cref="MaxTicks"/> it is done where it is.</summary>
    public void Waited()
    {
        if (Done || ++ticks <= MaxTicks)
            return;
        GaveUp = true;
        Done = true;
    }
}
