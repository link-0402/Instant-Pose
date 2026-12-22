using InstantPose.Camera;
using InstantPose.Game;
using InstantPose.Posing;

namespace InstantPose.Windows;

/// <summary>
/// Feet to ground and Sit on surface (<see cref="GroundSolver"/>) on the posed actor: one gesture on the body partial, one undo step, nothing
/// follows the ground afterwards. The solve runs on the pose the gesture hands over, as Natural joints does, with the floor asked for in the same
/// call, where the actor stands now. Framework thread only.
/// </summary>
internal sealed partial class PoseEditor
{
    private readonly IFloor floor = new FloorRay();

    /// <summary>The Both feet box: a foot lifted on purpose comes down too. Kept while the plugin runs.</summary>
    public bool GroundBothFeet { get; set; }

    /// <summary>What the last of the two actions found and did, for the Bridge tool; null when it never got to solve.</summary>
    public GroundResult? LastGround { get; private set; }

    /// <summary>How high the posed actor's shoes lift it (<see cref="GroundSolver.HeelHeight"/>), in world metres.</summary>
    public float GroundHeels => session.Actions.Place(ActorIndex) is { } place ? GroundSolver.HeelHeight(place.DrawOffset) : 0;

    /// <summary>The feet put on the ground under them, the hips moved so both legs reach. The report, or null when refused (why in <see cref="LastGesture"/>).</summary>
    public string? FeetToGround() => Ground("Feet to ground", sit: false);

    /// <summary>The hips put on the surface under them, then the feet on the ground. The report, or null when refused (why in <see cref="LastGesture"/>).</summary>
    public string? SitOnSurface() => Ground("Sit on surface", sit: true);

    private string? Ground(string name, bool sit)
    {
        LastGround = null;
        if (!session.GPose.IsGPosing)
        {
            LastGesture = "Enter GPose first.";
            return null;
        }
        if (!CanChange || Drag != null || BallDragging || FieldEditing || ExpressionDragging)
        {
            LastGesture = $"{name}: finish the current edit first.";
            return null;
        }
        // The body's own read: the editor's (Live) follows the chosen slot, which may be a weapon.
        var shown = new LiveSlot();
        if (!session.Writer.ReadLive(ActorIndex, SkeletonSlot.Body, shown) || shown.Partial(0) is not { } drawn)
        {
            LastGesture = $"{name}: the pose isn't ready yet.";
            return null;
        }
        if (!StartPart(0, name))
            return null;
        var partial = gesture!.Partial;
        var ask = new GroundRequest(PoseGizmo.World(shown.Position, shown.Rotation, shown.Scale), floor, GroundHeels, LockedIn(SkeletonSlot.Body, partial), GroundBothFeet, sit,
            drawn, session.Captures.Latest(gesture.Key)?.Final);
        var sent = false;
        try
        {
            sent = session.Gestures.Update(pose =>
            {
                LastGround = partial.Description is { } skeleton ? GroundSolver.Solve(skeleton, pose, ask) : null;
                return LastGround?.Pose;
            });
        }
        catch (Exception e)
        {
            session.Log.Error(e, $"{name} failed; its gesture was cancelled.");
            LastGround = null;
        }
        if (!sent)
        {
            session.Gestures.Cancel();
            Forget();
            LastGesture = $"{name}: {(LastGround is { Pose: null } unchanged ? unchanged.Message : "couldn't change the pose. Try again.")}";
            return LastGround is { Pose: null, Refused: false } ? LastGesture : null;
        }
        Finish();
        return LastGesture = LastGround!.Message;
    }
}
