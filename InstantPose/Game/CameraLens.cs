namespace InstantPose.Game;

/// <summary>What a lens change writes: the FoV offset, the distance (keep framing only) and what to tell the user, or null.</summary>
internal readonly record struct LensPlan(float Zoom, float? Distance, string? Note);

/// <summary>
/// Lens presets for the game camera: a full-frame lens's focal length (a 36 × 24 mm sensor) as the camera's whole field of view, and keep
/// framing, the dolly zoom. The game's FoV is the vertical angle in radians: its perspective matrix has M22 = 1 / tan(FoV / 2) and M11 = M22 /
/// aspect, and the picture shows the camera's FoV plus its offset (<c>Zoom</c>), measured in game (the vault's GPose and Motion Freeze note). So
/// a focal length f is a vertical FoV of 2 atan(12 / f), the angle across the sensor's 24 mm side, and the offset set is that minus the camera's
/// own FoV, held inside <see cref="CameraMaths.ZoomRange"/>. Keep framing multiplies the distance by tan(a / 2) / tan(b / 2) when the FoV goes
/// from a to b, so tan(FoV / 2) × distance, the height the view shows at the target, stays the same; the distance there is the real one to the
/// target, the offset's forward part taken off. No game access: the offline tests compile this file.
/// </summary>
internal static class CameraLens
{
    /// <summary>Half the full-frame sensor's height, millimetres.</summary>
    public const float HalfHeight = 12;

    /// <summary>The preset focal lengths, millimetres.</summary>
    public static readonly int[] Presets = [18, 24, 35, 50, 85, 135, 200];

    public const string NotPositive = "Enter a focal length above 0 mm.";
    public const string FreeFraming = "Only orbit cameras keep the framing: a free camera has no distance.";
    public const string OrthoLens = "Orthographic views zoom with Height instead.";
    public const string FixedFraming = "A fixed camera doesn't move with the distance, so the framing can't be kept.";

    /// <summary>The vertical FoV, radians, of a full-frame lens of <paramref name="focal"/> millimetres.</summary>
    public static float FoV(float focal) => 2 * MathF.Atan(HalfHeight / focal);

    /// <summary>The full-frame focal length, millimetres, whose vertical FoV is <paramref name="fov"/> radians.</summary>
    public static float Focal(float fov) => HalfHeight / MathF.Tan(fov / 2);

    /// <summary>What the distance is multiplied by when the FoV goes from <paramref name="from"/> to <paramref name="to"/>, so the subject keeps its size.</summary>
    public static float DistanceFactor(float from, float to) => MathF.Tan(from / 2) / MathF.Tan(to / 2);

    /// <summary>
    /// Why keep framing can't work on this camera, or null: a free camera, an orthographic view, or a fixed position (the update hook puts the
    /// camera there whatever its distance, <see cref="CameraMaths.Place"/>).
    /// </summary>
    public static string? FramingRefusal(bool free, bool ortho, bool fixedPosition) => free ? FreeFraming : ortho ? OrthoLens : fixedPosition ? FixedFraming : null;

    /// <summary>
    /// The writes for <paramref name="focal"/> millimetres on a camera now at <paramref name="now"/>: the offset that makes the camera's FoV plus it
    /// the lens's (the nearest reachable FoV, said so, when it is outside 1 to 165 degrees) and, with <paramref name="keepFraming"/>, the distance
    /// set so the camera's real distance to the target (the distance less <paramref name="forward"/>, the offset's forward part, which moves
    /// the camera toward the target) is times <see cref="DistanceFactor"/> from the FoV now, held inside the camera's distance limits (said so
    /// when held).
    /// </summary>
    public static LensPlan Plan(float focal, CameraValues now, bool keepFraming, float forward = 0)
    {
        var wanted = FoV(focal);
        var total = Math.Clamp(wanted, CameraMaths.MinFoV, CameraMaths.MaxFoV);
        var note = total != wanted ? $"{focal:0.#} mm is out of reach, so it's set to {Focal(total):0.#} mm." : null;
        if (!keepFraming)
            return new LensPlan(total - now.FoV, null, note);
        var want = (now.Distance - forward) * DistanceFactor(now.FoV + now.Zoom, total) + forward;
        var distance = CameraMaths.Clamp(want, now.MinDistance, now.MaxDistance);
        if (distance != want)
            note = (note != null ? note + " " : string.Empty) + $"Distance stops at {distance:0.##}, so the framing changes.";
        return new LensPlan(total - now.FoV, distance, note);
    }

    /// <summary>
    /// Sets the lens on the current game camera through its FoV offset (<see cref="CameraControl.SetZoom"/>, as the FoV row) and, with
    /// <paramref name="keepFraming"/>, its distance (<see cref="CameraControl.SetDistance"/>): one call, one undo step inside a camera list edit.
    /// Refused on an orthographic view, and keep framing on a free or fixed camera. Why not, or null, and the plan's note.
    /// </summary>
    public static (string? Problem, string? Note) Apply(CameraControl control, float focal, bool keepFraming)
    {
        if (!float.IsFinite(focal) || focal <= 0)
            return (NotPositive, null);
        if (control.Setup.Ortho)
            return (OrthoLens, null);
        if (keepFraming && FramingRefusal(control.Flight != null, control.Setup.Ortho, control.Setup.Fixed != null) is { } refused)
            return (refused, null);
        if (control.Live is not { } now)
            return (control.Problem ?? CameraControl.Unreadable, null);
        var plan = Plan(focal, now, keepFraming, control.Setup.Offset.Z);
        if (control.SetZoom(plan.Zoom) is { } why)
            return (why, null);
        if (plan.Distance is { } distance && control.SetDistance(distance) is { } held)
            return (held, plan.Note);
        return (null, plan.Note);
    }
}
