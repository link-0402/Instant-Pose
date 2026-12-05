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

/// <summary>The game side of tracking: whether the actor is still tracked, and a body bone's live world position with its skeleton's. Framework thread only.</summary>
internal interface ICameraBones
{
    /// <summary>Whether the tracker still has the actor at its index and address.</summary>
    bool Tracked(ActorId actor);

    /// <summary>The body bone's world position and its skeleton's (the actor's place), as last drawn; null when it can't be read now.</summary>
    (Vector3 Bone, Vector3 Root)? Read(ActorId actor, string bone);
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

    /// <summary>The view looking at <paramref name="point"/> from where it is; null when the point is at the camera or the result isn't finite.</summary>
    public static CameraScene? Aim(CameraScene scene, Vector3 point) =>
        CameraMaths.Finite(point) && CameraMaths.Finite(scene.Position) && Vector3.Distance(scene.Position, point) >= MinAim ? scene with { LookAt = point } : null;

    /// <summary>The view moved by <paramref name="shift"/>, its look-at as far, so it keeps looking the same way; null when not finite.</summary>
    public static CameraScene? Follow(CameraScene scene, Vector3 shift)
    {
        var next = scene with { Position = scene.Position + shift, LookAt = scene.LookAt + shift };
        return CameraMaths.Finite(next.Position) && CameraMaths.Finite(next.LookAt) ? next : null;
    }
}

/// <summary>
/// A camera's tracking as the camera update hook runs it, in the <see cref="CameraPlan"/> (made by the camera control while a game camera tracks
/// in Aim or Follow; kept while the tracking stays the same). After the game's update of the camera, while it is the active one: Aim puts the
/// look-at on the tracked point; Follow moves the camera and its look-at by how far the point has moved from its skeleton's place since tracking
/// began (so turning it on moves nothing, and the game's own follow of the actor isn't counted twice). The game works the view out again from its
/// angles and distance every frame, so nothing builds up, and a frame with no bone read writes nothing (no shift). No game access: the offline
/// tests compile this file. Framework thread only.
/// </summary>
internal sealed class CameraTracking(nint camera, CameraTrack track)
{
    // Follow: the point's offset from its skeleton's place the first time it read.
    private Vector3? rest;

    /// <summary>The camera tracking: the baseline's.</summary>
    public nint Camera { get; } = camera;

    public CameraTrack Track { get; } = track;

    /// <summary>The tracked point at the last update of the camera, or null when no bone read then.</summary>
    public Vector3? Point { get; private set; }

    /// <summary>Whether the last update of the camera wrote its view.</summary>
    public bool Wrote { get; private set; }

    public long Writes { get; private set; }

    /// <summary>After the game's update of <paramref name="caller"/>: its view aimed or moved, written only for the camera tracking while it is the active one.</summary>
    public CameraTrackStep After(ICameraGame game, nint caller, ICameraBones bones)
    {
        if (caller == 0 || caller != Camera || caller != game.ActiveCamera)
            return CameraTrackStep.Other;
        Wrote = false;
        Point = null;
        if (!bones.Tracked(Track.Actor))
            return CameraTrackStep.Gone;
        if (CameraTrackMaths.Read(Track, bones) is not { } read)
            return CameraTrackStep.Unread;
        Point = read.Point;
        if (game.ReadScene(caller) is not { } scene)
            return CameraTrackStep.Unread;
        var offset = read.Point - read.Root;
        var next = Track.Mode switch
        {
            CameraTrackMode.Aim => CameraTrackMaths.Aim(scene, read.Point),
            CameraTrackMode.Follow => CameraTrackMaths.Follow(scene, offset - (rest ??= offset)),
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
