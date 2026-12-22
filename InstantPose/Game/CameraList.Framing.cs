using System.Numerics;

namespace InstantPose.Game;

/// <summary>
/// One-click framing's shots (<see cref="CameraFraming"/>) on the current camera. A free or flying camera goes there at once. A game camera goes
/// as a flight's return does (<see cref="Place"/>), as if it had flown from its view now to the shot: settled over a few updates by the camera's
/// update hook, its offset (or fixed position) holding what its distance and angles don't, and one undo step once it has.
/// </summary>
internal sealed partial class CameraList
{
    public const string FramingUnavailable = "Shots can't be framed right now.";
    public const string ShotNotSettled = "The camera couldn't settle on the shot, so it stays where it got to.";

    /// <summary>Whether the current camera is settling on a shot (<see cref="Frame"/>).</summary>
    public bool Framing => Current.PlaceAt is { Shot: not null };

    /// <summary>
    /// Puts the current camera at <paramref name="shot"/>, keeping its roll and portrait: a game camera with its pan straightened, its distance
    /// the shot's and aiming at bones stopped (they stay picked). On the default camera it makes a new camera from the view first
    /// (<see cref="Create"/>), taken back when the shot is refused. One undo step, or part of the flight's on a flying game camera. Refused on a
    /// locked camera, one settling, and while the camera can't be set (a cutscene playing). Why not, or null.
    /// </summary>
    public string? Frame(CameraShot shot)
    {
        if (EditRefusal is { } refused)
            return refused;
        if (control.Problem is { } why)
            return why;
        Commit();
        if (control.Flight != null)
        {
            var failed = Edit(edit => (shot.Zoom is { } zoom ? edit.SetZoom(zoom) : null) ?? edit.SetFreePose(shot.Pose));
            Commit();
            return failed;
        }
        if (!control.CanPlace)
            return FramingUnavailable;
        var made = Current.Kind == CameraKind.Default;
        if (made && Create() is { } notMade)
            return notMade;
        var camera = Current;
        string? problem;
        if (control.View is { } view && control.ViewPose is { } pose)
        {
            camera.Setup = control.Setup;
            camera.View = view;
            camera.TrackRest = control.TrackRest;
            camera.FlownFrom = pose;
            problem = Place(camera, new CameraReturn(shot.Pose, shot.Zoom ?? view.Zoom, view.Roll, control.Setup.Portrait, shot));
        }
        else
            problem = CameraControl.Unreadable;
        if (problem == null)
            return null;
        camera.FlownFrom = null;
        if (made)
        {
            cameras.Remove(camera);
            Current = cameras[0];
        }
        return problem;
    }

    /// <summary>A camera's saved values as <paramref name="shot"/> has them, its angles, FoV offset, roll and portrait aside (<see cref="Place"/> sets those).</summary>
    private static (CameraSetup Setup, CameraView View) Framed(VirtualCamera camera, CameraShot shot) =>
        (camera.Setup with
        {
            OrthoHeight = shot.OrthoHeight ?? camera.Setup.OrthoHeight,
            Track = camera.Setup.Track is { Mode: CameraTrackMode.Aim } aim ? aim with { Mode = CameraTrackMode.None } : camera.Setup.Track,
        }, camera.View with { Pan = Vector2.Zero, Distance = camera.Setup.Fixed != null ? camera.View.Distance : shot.Distance });
}
