using System.Numerics;
using InstantPose.Game;
using InstantPose.Posing;

namespace InstantPose.Windows;

/// <summary>
/// The panel and the test bridge share this one pick. The surface belongs only to its request. Cancelling just drops the task, so even a
/// build that finishes after the next pick started can never install its result in that pick. Game reads and writes stay on the framework thread.
/// </summary>
internal sealed class LightPlacementTool(PoseSession session)
{
    private LightPlacement? placement;
    private ActorPose? actor;
    private int rebuilds;
    private readonly LiveSlot initial = new(), current = new();

    public bool Active => placement != null;
    public bool Dragging => placement?.Distance != null;
    public bool Bridge { get; private set; }
    public bool IgnoreHair { get; private set; }
    public int LightId { get; private set; }
    public int ActorIndex { get; private set; }
    public LightPlacementMode Mode { get; private set; }
    public Task<SurfaceBuild>? Build { get; private set; }
    public LightPlacementHit? Hit { get; private set; }

    private string? Blocked(int id) =>
        !session.GPose.IsGPosing ? "Enter GPose first." :
        session.BoneLinks.Find(BoneLinkTarget.Light(id)) != null ? "Detach the light from its bone first." :
        session.HeldBy(Together.SceneKind.Light, id);

    private string? Busy() =>
        session.Still.Running ? "Wait for the picture to finish." :
        session.CameraControl.Flight != null ? "Leave Fly first." :
        session.Cutscene.State != CutsceneState.Stopped ? "Stop the cutscene first." : null;

    public string? Refusal(LightView view, LightRead read) => Blocked(view.Id) ?? Busy() ?? LightPlacement.Refusal(view, read);

    public string? Begin(int lightId, int actorIndex, LightPlacementMode mode, bool bridge = false, bool ignoreHair = false)
    {
        if (Active)
            return "Finish placing the light first.";
        Hit = null;
        if (!session.GPose.IsGPosing || session.Lights.Find(lightId) is not { } view || session.Lights.Read(lightId) is not { } read)
            return "Pick a light in GPose first.";
        if (Refusal(view, read) is { } why)
            return why;
        if (session.Tracker.Find(actorIndex) is not { } target || !session.Writer.ReadLive(actorIndex, SkeletonSlot.Body, initial) ||
            initial.Partial(0) == null)
            return "The actor's body isn't drawn.";

        (LightId, ActorIndex, Mode, Bridge) = (lightId, actorIndex, mode, bridge);
        IgnoreHair = ignoreHair;
        actor = target;
        rebuilds = target.Body.Rebuilds;
        placement = new LightPlacement(session.Lights, view, () => Blocked(lightId), session.SceneHistory.Commit);
        Build = session.Surfaces.BuildAsync(actorIndex, Vector3.Zero, float.PositiveInfinity, new HashSet<string>());
        return null;
    }

    /// <summary>Check while the build runs too. The writer validates the current draw object. A redraw replaces its model.</summary>
    public string? Check() => Check(out _);

    private string? Check(out LightValues light)
    {
        light = default;
        if (placement == null)
            return "Click Place on actor first.";
        if ((Busy() ?? placement.Read(out light)) is { } why)
            return Stop(why);
        if (actor == null || session.Tracker.Find(ActorIndex) != actor || actor.Body.Rebuilds != rebuilds ||
            !session.Writer.ReadLive(ActorIndex, SkeletonSlot.Body, current) || initial.Model != current.Model)
            return Stop("The actor changed. Pick again.");
        if (!LightPlacement.SamePose(initial, current, IgnoreHair))
            return Stop("The actor moved. Pause motion and pick again.");
        if (Build is { IsCompleted: true } build)
        {
            if (!build.IsCompletedSuccessfully)
                return Stop(build.Exception?.GetBaseException().Message ?? "Couldn't read the actor.");
            if (build.Result.Surface.TriangleCount == 0)
                return Stop(build.Result.Problems.FirstOrDefault() ?? "Couldn't read the actor's surface.");
        }
        return null;
    }

    /// <summary>A null ray means the cursor is over UI or outside the image. A miss is safe to pass over, never to release on.</summary>
    public string? Input(LightPlacementInput input, (Vector3 Origin, Vector3 Direction)? ray, float wheel = 0)
    {
        Hit = null;
        if (Check(out var light) is { } why)
            return why;
        if (Build is not { IsCompletedSuccessfully: true } build)
            return "Reading the actor…";
        var drag = placement!;
        LightPlacementHit? hit = null;
        var miss = ray is { } r
            ? LightPlacement.Pick(build.Result.Surface, r.Origin, r.Direction, Mode, light, drag.Distance, out hit, IgnoreHair)
            : "Point at the selected actor.";
        Hit = hit;
        if (drag.Step(input, hit, wheel) is { } problem)
            return Stop(problem);
        if (input == LightPlacementInput.Release)
            End();
        return miss;
    }

    public string? Cancel()
    {
        var problem = placement?.Cancel();
        Hit = null;
        End();
        return problem;
    }

    private string Stop(string reason) => Cancel() ?? reason;

    private void End()
    {
        placement = null;
        Bridge = false;
        Build = null;
        actor = null;
        initial.Clear();
        current.Clear();
    }
}
