using System.Numerics;
using FFXIVClientStructs.FFXIV.Client.Game.Object;
using InstantPose.Game;

namespace InstantPose.Windows;

/// <summary>Where a lighting setup is set: the actor, its head in the world (the centre), the front's yaw and a note when the camera was overhead.</summary>
internal readonly record struct LightSetupSpot(ActorId Subject, Vector3 Centre, float Yaw, string? Note);

/// <summary>
/// The lighting setups' game side (lighting-setups-map L2), for the Bridge tool now and the Scene window's panel later: the subject (the actor
/// named, else the GPose target when tracked, else your GPose character), its head read live (<see cref="IBoneLinkGame.Bone"/> on
/// <see cref="HeadBone"/>), the camera (<see cref="ILightGame.CameraPose"/>, where a new light is made) and the actor's facing for the overhead
/// fallback (its game object's yaw, 0 facing +Z, as <see cref="ActorActions.PlaceAt"/> writes it), handed to <see cref="LightSetupGroups"/>. An
/// actor whose skeleton doesn't read yet, or whose model has no head bone, is refused, saying which. Turn to camera and Move to actor read the
/// camera or the head again; neither follows by itself. A store change with <c>persist</c> false (the Bridge's) goes to the store's unsaved
/// copy. Framework thread only.
/// </summary>
internal sealed unsafe class LightSetupActions(PoseSession session, ActorRoster roster)
{
    /// <summary>The head bone, a setup's centre.</summary>
    public const string HeadBone = "j_kao";

    public const string Overhead = "The camera is straight above or below the head, so the setup faces the way the actor faces.";
    public const string SubjectGone = "The actor this setup was placed on is gone. Use Set centre to choose another.";

    /// <summary>The setup of this name in the built-in list or in yours, or null.</summary>
    public LightSetupRecord? Find(string name, bool builtIn) => builtIn ? session.BuiltInLightSetups.Find(name) : session.LightSetups.Find(name);

    /// <summary>The subject: the actor at <paramref name="index"/> when given, else the GPose target when tracked, else your GPose character; or why none.</summary>
    public (ActorId? Actor, string? Problem) Subject(int? index)
    {
        if (index is { } named)
            return Tracked(named) is { } actor ? (actor, null) : (null, "That actor isn't in GPose.");
        if (roster.TargetIndex is { } target && Tracked(target) is { } aimed)
            return (aimed, null);
        return Tracked(session.YourCopy.Index) is { } you ? (you, null) : (null, "Your GPose character isn't loaded yet.");
    }

    /// <summary>The actor's head in the world and its facing (yaw), or null with why: gone, its skeleton not read yet, or no head bone.</summary>
    public (Vector3 Head, float Facing)? Head(ActorId actor, out string? problem)
    {
        problem = null;
        if (session.Tracker.Find(actor.ObjectIndex) is not { } pose || pose.Address != actor.Address || session.Tracker.Resolve(actor) == 0)
        {
            problem = "The actor is gone.";
            return null;
        }
        var name = session.ShownName(pose);
        var model = pose.Body.Model;
        // A skeleton read with no head bone is a model that has none; one not read yet, or a head that doesn't read live (a redraw), waits.
        if (model.BoneCount > 0 && model.FirstVisible(HeadBone) == null)
        {
            problem = $"{name} has no head, so a lighting setup can't be placed on it. Mounts, minions and monster models have none.";
            return null;
        }
        if (model.BoneCount == 0 || session.Bones?.Bone(actor, HeadBone) is not { } head || !CameraMaths.Finite(head.Position))
        {
            problem = $"{name}'s skeleton hasn't loaded yet. Try again in a moment.";
            return null;
        }
        return (head.Position, ((GameObject*)actor.Address)->Rotation);
    }

    /// <summary>The frame for the actor now: its head and the front towards the camera (its facing with the camera overhead, with a note); or why not.</summary>
    public LightSetupSpot? Spot(ActorId actor, out string? problem)
    {
        if (Head(actor, out problem) is not { } head)
            return null;
        if (Camera() is not { } camera)
        {
            problem = LightList.NoCamera;
            return null;
        }
        var (yaw, fellBack) = LightSetupMath.Front(head.Head, camera, head.Facing);
        return new LightSetupSpot(actor, head.Head, yaw, fellBack ? Overhead : null);
    }

    /// <summary>
    /// Places <paramref name="setup"/> at the subject (<see cref="Subject"/>): a Lights folder named for it, holding its lights, with a centre. The
    /// folder, or null with why (nothing left behind); and a note (the overhead fallback, lights made with a problem).
    /// </summary>
    public (Guid? Folder, string? Problem, string? Note) Place(LightSetupRecord setup, int? index)
    {
        if (!session.LightGame.InGPose)
            return (null, LightList.NotInGPose, null);
        var (actor, why) = Subject(index);
        if (actor is not { } subject)
            return (null, why, null);
        if (Spot(subject, out var problem) is not { } spot)
            return (null, problem, null);
        var (folder, refused, note) = session.LightGroups.Place(setup, spot.Centre, spot.Yaw, subject);
        return (folder, refused, folder == null ? null : Join(spot.Note, note));
    }

    /// <summary>Set centre: the subject's head and the camera now become the Lights folder's centre and front. Why not, or null; and the overhead note.</summary>
    public (string? Problem, string? Note) SetCentre(Guid folder, int? index)
    {
        var (actor, why) = Subject(index);
        if (actor is not { } subject)
            return (why, null);
        if (Spot(subject, out var problem) is not { } spot)
            return (problem, null);
        var refused = session.LightGroups.SetCentre(folder, spot.Centre, spot.Yaw, subject);
        return (refused, refused == null ? spot.Note : null);
    }

    /// <summary>
    /// Turn to camera: the front read again from the camera now (the subject's facing with the camera overhead, else the front kept), the lights
    /// turned by the change. Why not, or null; and the overhead note.
    /// </summary>
    public (string? Problem, string? Note) TurnToCamera(Guid folder)
    {
        if (Group(folder, out var group) is { } why)
            return (why, null);
        if (Camera() is not { } camera)
            return (LightList.NoCamera, null);
        var facing = group.Subject is { } subject && Head(subject, out _) is { } head ? head.Facing : group.Yaw;
        var (yaw, fellBack) = LightSetupMath.Front(group.Centre, camera, facing);
        var refused = session.LightGroups.TurnTo(folder, yaw);
        return (refused, refused == null && fellBack ? Overhead : null);
    }

    /// <summary>
    /// Move to actor: the head read again (the actor at <paramref name="index"/> when given, else the one the centre was set on), the lights
    /// shifted by the change. Why not, or null.
    /// </summary>
    public string? MoveToActor(Guid folder, int? index)
    {
        if (Group(folder, out var group) is { } why)
            return why;
        ActorId subject;
        if (index != null)
        {
            var (actor, refused) = Subject(index);
            if (actor is not { } named)
                return refused;
            subject = named;
        }
        else if (group.Subject is { } kept && session.Tracker.Resolve(kept) != 0)
            subject = kept;
        else
            return SubjectGone;
        if (Head(subject, out var problem) is not { } head)
            return problem;
        return session.LightGroups.MoveTo(folder, head.Head, subject);
    }

    /// <summary>Saves the folder's lights as your setup <paramref name="name"/>, replacing one of that name. The setup, or why not.</summary>
    public (LightSetupRecord? Setup, string? Problem) Save(Guid folder, string name, string description, bool persist = true)
    {
        if (LightSetupStore.NameProblem(name) is { } bad)
            return (null, bad);
        var (setup, why) = session.LightGroups.Capture(folder, name, description);
        if (setup == null)
            return (null, why);
        return session.LightSetups.Save(setup, persist) is { } refused ? (null, refused) : (session.LightSetups.Find(setup.Name), null);
    }

    /// <summary>
    /// Puts the light, or with <paramref name="clone"/> a copy of it, on the subject's (<see cref="Subject"/>) other side as the camera sees it
    /// (<see cref="LightSetupMath.Mirror"/>). The light, or null with why not.
    /// </summary>
    public (LightView? Light, string? Problem) Mirror(int id, bool clone)
    {
        if (!session.LightGame.InGPose)
            return (null, LightList.NotInGPose);
        var (actor, why) = Subject(null);
        if (actor is not { } subject)
            return (null, why);
        if (Spot(subject, out var problem) is not { } spot)
            return (null, problem);
        if (session.Lights.Read(id) is not { } read)
            return (null, "The light is gone.");
        var target = id;
        string? note = null;
        if (clone)
        {
            (var made, note) = session.Lights.Clone(id);
            if (made == null)
                return (null, note);
            target = made.Id;
        }
        var refused = session.Lights.Set(target, LightSetupMath.Mirror(read.Values, spot.Centre, spot.Yaw), LightFields.Position | LightFields.Rotation);
        return (session.Lights.Find(target), refused ?? note);
    }

    /// <summary>The camera's position now, or null when it can't be read.</summary>
    public Vector3? Camera() => session.LightGame.CameraPose is { } pose && FreeCameraMotion.Finite(pose) ? pose.Position : null;

    private string? Group(Guid folder, out LightSetupGroup group)
    {
        group = null!;
        if (session.Tree.Find(folder) == null)
            return SceneTree.NoFolder;
        if (session.LightGroups.Find(folder) is not { } found)
            return LightSetupGroups.NoCentre;
        group = found;
        return null;
    }

    /// <summary>The actor tracked at the index, or null.</summary>
    private ActorId? Tracked(int objectIndex)
    {
        if (session.Tracker.Find(objectIndex) is not { } actor)
            return null;
        var id = new ActorId(objectIndex, actor.Address);
        return session.Tracker.Resolve(id) != 0 ? id : null;
    }

    private static string? Join(string? a, string? b) => a == null ? b : b == null ? a : $"{a} {b}";
}
