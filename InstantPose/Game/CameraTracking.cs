using System.Numerics;

namespace InstantPose.Game;

/// <summary>
/// How a camera follows its tracked bones (row 106): not at all (the bones kept for later), its look-at on them (Ktisis's "Pan"), or keeping its
/// offset to them (Ktisis's "Follow"). Ktisis's third mode, which mixes the two, isn't one here.
/// </summary>
internal enum CameraTrackMode
{
    None,
    Aim,
    Follow,
}

/// <summary>
/// The bones a camera tracks: the mode, the actor, and its body bones by name, whose world positions are averaged into the tracked point. The
/// bones compare by value, so a setup with the same tracking is the same setup (undo steps, camera switches).
/// </summary>
internal sealed record CameraTrack(CameraTrackMode Mode, ActorId Actor, IReadOnlyList<string> Bones)
{
    public const int MaxBones = 64;
    public const int MaxName = 64;

    public bool Equals(CameraTrack? other) => other is not null && Mode == other.Mode && Actor == other.Actor && Bones.SequenceEqual(other.Bones);

    public override int GetHashCode() => HashCode.Combine(Mode, Actor, Bones.Count);

    /// <summary>Why <paramref name="mode"/> and <paramref name="bones"/> can't be tracked (a clause), or null.</summary>
    public static string? Problem(CameraTrackMode mode, IReadOnlyList<string?> bones) =>
        !Enum.IsDefined(mode) ? "its mode isn't None, Aim or Follow"
        : bones.Count == 0 ? "it has no bones"
        : bones.Count > MaxBones ? $"it has more than {MaxBones} bones"
        : bones.Any(bone => string.IsNullOrWhiteSpace(bone) || bone.Length > MaxName) ? $"a bone's name is empty or longer than {MaxName} characters"
        : null;
}

/// <summary>
/// The game side of tracking: whether the actor is still tracked, a body bone's live world position with its skeleton's, and the actor the
/// camera orbits with its skeleton's place. Framework thread only.
/// </summary>
internal interface ICameraBones
{
    /// <summary>Whether the tracker still has the actor at its index and address.</summary>
    bool Tracked(ActorId actor);

    /// <summary>The body bone's world position and its skeleton's (the actor's place), as last drawn; null when it can't be read now.</summary>
    (Vector3 Bone, Vector3 Root)? Read(ActorId actor, string bone);

    /// <summary>
    /// The tracked actor the camera orbits (the game's own answer, asked on the tick) and its game object's position, the place the game's orbit
    /// follows (a walk moves it, an Actor transform move of the drawn skeleton doesn't); null when it orbits nothing, an actor not tracked, or the place
    /// isn't finite.
    /// </summary>
    (ActorId Actor, Vector3 Root)? Orbited(nint camera);
}

/// <summary>What one camera update's tracking did.</summary>
internal enum CameraTrackStep
{
    /// <summary>Another camera than the one tracking, or not the active one: nothing.</summary>
    Other,

    /// <summary>The view was written.</summary>
    Wrote,

    /// <summary>No bone read, or the view it would give isn't sound: nothing written, the game's own view stands this frame.</summary>
    Unread,

    /// <summary>The actor is no longer tracked: nothing written; the tick drops the tracking.</summary>
    Gone,
}

/// <summary>
/// The tracking's pure maths (Ktisis's <c>CameraModule.CalculateAveragePosition</c> and <c>CameraCalculateLookPositionDetour</c>, GPL-3.0, as
/// behaviour only): the average of the bones that read, never a division by nothing (Ktisis's gives NaN when no bone reads), the look-at put on
/// the point, or the camera and its look-at moved together. No game access: the offline tests compile this file.
/// </summary>
internal static class CameraTrackMaths
{
    /// <summary>A point closer than this to the camera gives no direction to look along: Aim writes nothing.</summary>
    public const float MinAim = 1e-3f;

    /// <summary>A look along the camera's up vector closer than this (the cosine between them) gives no view to roll by: Aim writes nothing.</summary>
    public const float MaxAimUp = 0.9999f;

    /// <summary>The average of the finite points, or null when there is none.</summary>
    public static Vector3? Average(IEnumerable<Vector3?> points)
    {
        var sum = Vector3.Zero;
        var count = 0;
        foreach (var point in points)
            if (point is { } at && CameraMaths.Finite(at))
            {
                sum += at;
                count++;
            }
        return count > 0 ? sum / count : null;
    }

    /// <summary>
    /// The tracked point (the average of the bones that read with a finite place) and the average place of their skeleton, or null when none
    /// reads.
    /// </summary>
    public static (Vector3 Point, Vector3 Root)? Read(CameraTrack track, ICameraBones bones)
    {
        var points = new List<Vector3?>(track.Bones.Count);
        var roots = new List<Vector3?>(track.Bones.Count);
        foreach (var bone in track.Bones)
            if (bones.Read(track.Actor, bone) is { } read && CameraMaths.Finite(read.Bone) && CameraMaths.Finite(read.Root))
            {
                points.Add(read.Bone);
                roots.Add(read.Root);
            }
        return Average(points) is { } point && Average(roots) is { } root ? (point, root) : null;
    }

    /// <summary>
    /// The view looking at <paramref name="point"/> from where it is, the game's up vector kept; null when the point is at the camera, straight
    /// above or below it along that up vector (or the up vector is no direction), or the result isn't finite.
    /// </summary>
    public static CameraScene? Aim(CameraScene scene, Vector3 point)
    {
        if (!CameraMaths.Finite(point) || !CameraMaths.Finite(scene.Position) || !(Vector3.Distance(scene.Position, point) >= MinAim))
            return null;
        var up = scene.Up.Length();
        var along = Vector3.Dot(Vector3.Normalize(point - scene.Position), scene.Up) / up;
        return MathF.Abs(along) <= MaxAimUp ? scene with { LookAt = point } : null;
    }

    /// <summary>The view moved by <paramref name="shift"/>, its look-at as far, so it keeps looking the same way; null when not finite.</summary>
    public static CameraScene? Follow(CameraScene scene, Vector3 shift)
    {
        var next = scene with { Position = scene.Position + shift, LookAt = scene.LookAt + shift };
        return CameraMaths.Finite(next.Position) && CameraMaths.Finite(next.LookAt) ? next : null;
    }
}

/// <summary>
/// A camera's tracking as the camera update hook runs it, in the <see cref="CameraPlan"/> (made by the camera control while a game camera tracks
/// in Aim or Follow; kept while the tracking stays the same). The bones are read after the pose writer (<see cref="Sample"/>, from its
/// <c>AfterWrite</c> and when the control makes the tracking), never inside the camera's update. After the game's update of the camera, while it
/// is the active one, the hook uses the last sample: Aim puts the look-at on the tracked point; Follow moves the camera and its look-at by how
/// far the point has moved from the place of the actor the camera orbits since tracking began (so turning it on moves nothing, the game's own
/// orbit of that actor isn't counted twice, and moving the tracked actor as a whole moves the camera with it unless it is the one orbited). The
/// game works the view out again from its angles and distance every frame, so nothing builds up, and a frame with no bone read writes nothing
/// (no shift). No game access: the offline tests compile this file. Framework thread only.
/// </summary>
/// <param name="rest">Follow's offset kept from before (a camera switched back to, <see cref="CameraList"/>); null takes it at the first read.</param>
internal sealed class CameraTracking(nint camera, CameraTrack track, Vector3? rest = null)
{
    // The last sample: the tracked point and Follow's reference (the orbited actor's place), each null when it didn't read.
    private (Vector3? Point, Vector3? Reference)? sample;

    /// <summary>The camera tracking: the baseline's.</summary>
    public nint Camera { get; } = camera;

    public CameraTrack Track { get; } = track;

    /// <summary>Follow's offset of the point from the orbited actor's place when tracking began; null until it first read.</summary>
    public Vector3? Rest { get; private set; } = rest;

    /// <summary>The tracked point at the last update of the camera, or null when no bone read then.</summary>
    public Vector3? Point { get; private set; }

    /// <summary>Whether the last update of the camera wrote its view.</summary>
    public bool Wrote { get; private set; }

    public long Writes { get; private set; }

    /// <summary>
    /// Reads the tracked point and, for Follow, the place it is kept relative to, for the next updates of the camera: the orbited actor's game
    /// object position, which the game's orbit already follows, whether or not it is the tracked actor. So a walk isn't counted twice, and an
    /// Actor transform move (the drawn skeleton only) is followed. Nothing read (a redraw, no orbited actor that is tracked) leaves the sample empty, so
    /// the updates write nothing. After the pose writer, on the framework thread.
    /// </summary>
    public void Sample(ICameraBones bones)
    {
        if (CameraTrackMaths.Read(Track, bones) is not { } read)
        {
            sample = (null, null);
            return;
        }
        Vector3? reference = null;
        if (Track.Mode == CameraTrackMode.Follow && bones.Orbited(Camera) is { } orbited && CameraMaths.Finite(orbited.Root))
            reference = orbited.Root;
        sample = (read.Point, reference);
    }

    /// <summary>After the game's update of <paramref name="caller"/>: its view aimed or moved, written only for the camera tracking while it is the active one.</summary>
    public CameraTrackStep After(ICameraGame game, nint caller, ICameraBones bones)
    {
        if (caller == 0 || caller != Camera || caller != game.ActiveCamera)
            return CameraTrackStep.Other;
        Wrote = false;
        Point = null;
        if (!bones.Tracked(Track.Actor))
            return CameraTrackStep.Gone;
        if (sample is not { Point: { } point } now)
            return CameraTrackStep.Unread;
        Point = point;
        if (game.ReadScene(caller) is not { } scene)
            return CameraTrackStep.Unread;
        var next = Track.Mode switch
        {
            CameraTrackMode.Aim => CameraTrackMaths.Aim(scene, point),
            CameraTrackMode.Follow when now.Reference is { } reference => CameraTrackMaths.Follow(scene, point - reference - (Rest ??= point - reference)),
            _ => null,
        };
        if (next is not { } view)
            return CameraTrackStep.Unread;
        game.WriteScene(caller, view);
        Wrote = true;
        Writes++;
        return CameraTrackStep.Wrote;
    }
}
