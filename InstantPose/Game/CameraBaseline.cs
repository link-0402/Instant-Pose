using System.Numerics;

namespace InstantPose.Game;

/// <summary>The game camera's fields a camera feature may write, one bit each, for the touched set.</summary>
[Flags]
internal enum CameraFields
{
    None = 0,
    Distance = 1 << 0,
    InterpDistance = 1 << 1,
    MinDistance = 1 << 2,
    MaxDistance = 1 << 3,
    FoV = 1 << 4,
    DirH = 1 << 5,
    DirV = 1 << 6,
    DirVMin = 1 << 7,
    DirVMax = 1 << 8,
    Zoom = 1 << 9,
    Pan = 1 << 10,
    Roll = 1 << 11,
    Collide = 1 << 12,
    IsOrtho = 1 << 13,
    OrthoHeight = 1 << 14,
    Ortho = IsOrtho | OrthoHeight,
    All = (1 << 15) - 1,
}

/// <summary>
/// The game camera's values a camera feature may write: distance with its limits and the distance the game eases toward, the FoV, the angles
/// (<c>DirH</c>, <c>DirV</c>) with the pitch limits, four fields ClientStructs doesn't name (zoom, pan, roll, collide; see
/// <c>CameraLayout</c> in <c>CameraState.cs</c>), and its render camera's orthographic switch and height (P9.9; false and 0 without a render
/// camera).
/// </summary>
internal readonly record struct CameraValues(
    float Distance, float InterpDistance, float MinDistance, float MaxDistance, float FoV,
    float DirH, float DirV, float DirVMin, float DirVMax,
    float Zoom, Vector2 Pan, float Roll, Vector2 Collide, bool IsOrtho = false, float OrthoHeight = 0);

/// <summary>The scene camera's view as the game's update leaves it: position, look-at and up (<c>SceneCamera</c>'s <c>Vector_1</c>).</summary>
internal readonly record struct CameraScene(Vector3 Position, Vector3 LookAt, Vector3 Up);

/// <summary>The game's camera as the baseline, the camera control and the free camera need it (<c>CameraState</c>). Framework thread only.</summary>
internal interface ICameraGame
{
    /// <summary>The active camera's address, or 0 without one.</summary>
    nint ActiveCamera { get; }

    /// <summary>The camera's values, or null when it can't be read.</summary>
    CameraValues? Read(nint camera);

    /// <summary>Writes only <paramref name="fields"/> of <paramref name="values"/> into the camera.</summary>
    void Write(nint camera, CameraValues values, CameraFields fields);

    /// <summary>The camera's scene view, or null for no camera.</summary>
    CameraScene? ReadScene(nint camera);

    /// <summary>Writes the camera's scene position, look-at and up.</summary>
    void WriteScene(nint camera, CameraScene scene);

    /// <summary>The camera's zoom mode (first or third person) as a number; 0 for no camera.</summary>
    int ZoomMode(nint camera);

    /// <summary>Where the camera's view matrix puts the eye (the view's inverse), or null.</summary>
    Vector3? Eye(nint camera);
}

/// <summary>
/// The game camera as it was when GPose began, put back when GPose ends and on unload. The game's GPose camera is also its normal camera, so a
/// change left on it outlives GPose (Brio's own camera writes do; p5-map section 6). Only the fields a camera feature changed are put back
/// (<see cref="Touch"/> marks them before the write), and only into the camera the baseline came from while it is still the active one; the
/// game's own changes (the user's turns and zoom) are never undone; Instant Edit's free camera puts its fields back the same way
/// (<c>Ui/Timeline/FreeCamera.cs</c>, <c>Off</c>). A restore runs once, then the baseline is gone; <see cref="PutBack"/> puts some fields
/// back and keeps it (a reset). No game access: the
/// offline tests compile this file. Framework thread only.
/// </summary>
internal sealed class CameraBaseline(ICameraGame game, Action<string>? warn = null)
{
    /// <summary>The camera the baseline came from; 0 without a baseline.</summary>
    public nint Address { get; private set; }

    /// <summary>The values when the baseline was taken; null without one.</summary>
    public CameraValues? Values { get; private set; }

    /// <summary>The fields a camera feature changed since the baseline was taken.</summary>
    public CameraFields Touched { get; private set; }

    public bool Taken => Values != null;

    /// <summary>
    /// Takes the active camera's values as the baseline, with nothing touched. False, with no baseline, when there is no camera or it can't be
    /// read. A baseline already taken is kept: only <see cref="Restore"/> ends one.
    /// </summary>
    public bool Take()
    {
        if (Taken)
            return true;
        var camera = game.ActiveCamera;
        if (camera == 0 || game.Read(camera) is not { } values)
            return false;
        Address = camera;
        Values = values;
        Touched = CameraFields.None;
        return true;
    }

    /// <summary>
    /// Marks <paramref name="fields"/> as changed by a camera feature, before it writes them. False, marking nothing, without a baseline or when
    /// the active camera isn't the baseline's: the feature must not write then.
    /// </summary>
    public bool Touch(CameraFields fields)
    {
        if (!Taken || game.ActiveCamera != Address)
            return false;
        Touched |= fields & CameraFields.All;
        return true;
    }

    /// <summary>
    /// Puts back those of <paramref name="fields"/> a feature touched, as the baseline holds them, and marks them untouched again; the
    /// baseline stays (a camera feature's reset). Nothing without a baseline or when the active camera isn't the baseline's. The fields put
    /// back.
    /// </summary>
    public CameraFields PutBack(CameraFields fields)
    {
        if (Values is not { } values || game.ActiveCamera != Address)
            return CameraFields.None;
        var back = fields & Touched;
        if (back == CameraFields.None)
            return CameraFields.None;
        game.Write(Address, values, back);
        Touched &= ~back;
        return back;
    }

    /// <summary>
    /// Puts the touched fields back as the baseline holds them, then forgets the baseline. Nothing is written when nothing was touched, or when
    /// the active camera is no longer the baseline's (the address may hold another camera, or nothing). The fields put back.
    /// </summary>
    public CameraFields Restore(string reason)
    {
        if (Values is not { } values)
            return CameraFields.None;
        var address = Address;
        var touched = Touched;
        Address = 0;
        Values = null;
        Touched = CameraFields.None;
        if (touched == CameraFields.None)
            return CameraFields.None;
        if (game.ActiveCamera != address)
        {
            warn?.Invoke($"The camera changed ({reason}): the camera fields {touched} were left as they are.");
            return CameraFields.None;
        }
        try
        {
            game.Write(address, values, touched);
        }
        catch (Exception e)
        {
            warn?.Invoke($"Putting the camera back failed ({reason}): {e.GetType().Name}: {e.Message}");
            return CameraFields.None;
        }
        return touched;
    }
}
