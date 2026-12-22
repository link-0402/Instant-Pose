using InstantPose.Posing;

namespace InstantPose.Game;

/// <summary>
/// Which actor takes which person's pose: the picked actors in the order they were picked, until two are swapped. A change of the picks starts
/// the order again. No game access.
/// </summary>
internal sealed class GroupAssignment(int people)
{
    private readonly ActorId?[] actors = new ActorId?[people];
    private ActorId[] picked = [];

    /// <summary>The actor for each person, null where none is picked yet.</summary>
    public IReadOnlyList<ActorId?> Actors => actors;

    /// <summary>How many more actors must be picked.</summary>
    public int Missing => actors.Count(actor => actor == null);

    /// <summary>Takes the picks as they are now; the first ones when there are more than people.</summary>
    public void Follow(IReadOnlyList<ActorId> picks)
    {
        if (picks.SequenceEqual(picked))
            return;
        picked = [.. picks];
        for (var i = 0; i < actors.Length; i++)
            actors[i] = i < picked.Length ? picked[i] : null;
    }

    /// <summary>Swaps the actors of two people.</summary>
    public void Swap(int a, int b) => (actors[a], actors[b]) = (actors[b], actors[a]);

    /// <summary>What to do about the actors missing, or null when there are enough.</summary>
    public static string? MissingText(int missing) => missing switch
    {
        <= 0 => null,
        1 => "Pick 1 more actor in the actor list.",
        _ => $"Pick {missing} more actors in the actor list.",
    };
}

/// <summary>
/// The game a group pose loads into (the adapter's: <c>GroupPoseActions</c>). Each call names an actor by index and address and is checked again
/// against them. Framework thread only.
/// </summary>
internal interface IGroupPoseGame
{
    bool InGPose { get; }

    /// <summary>Why no actor can be changed now (an edit under way, a scene loading), or null.</summary>
    string? Refusal { get; }

    bool Tracked(ActorId actor);

    /// <summary>Whether the actor is another GPose Together member's, which is never changed.</summary>
    bool Theirs(ActorId actor);

    /// <summary>Where the actor shows now, or null when it can't be read.</summary>
    GroupStand? Stand(ActorId actor);

    /// <summary>The actor's body skeleton, or null.</summary>
    Skeleton? Body(ActorId actor);

    /// <summary>Whether the copies of the actor's pose are there, asked for from the first call on (until <see cref="StopWatching"/>).</summary>
    bool PoseReady(ActorId actor);

    /// <summary>Puts the pose, its weights and the model transform on the actor as one undo step; to be tried again, or why it can't be (final).</summary>
    (bool Retry, string? Problem) ApplyPose(ActorId actor, ScenePose pose, ImportOptions options);

    /// <summary>Runs a change of several actors as one undo step for all of them, every one put back when it returns false (<see cref="PoseGestures.Joint"/>).</summary>
    bool Joint(Func<bool> change);

    void StopWatching();
}

/// <summary>
/// Puts a group pose on actors already there: waits until every one's pose is copied (at most <see cref="WaitFrames"/>), then applies all of them
/// in one tick as one undo step, all or none. An actor that can't take its pose yet has it tried again; one that never will ends the load. The first actor stays where it stands and the others go around it (<see cref="GroupPlaces"/>), or
/// with moving off everyone stays. Nobody is spawned, dressed or lit, and no camera moves. No game access: the offline tests compile this file.
/// Framework thread only.
/// </summary>
internal sealed class GroupPoseLoader(IGroupPoseGame game)
{
    /// <summary>Frames the actors' pose copies and an edit under way get before the load gives up.</summary>
    public const int WaitFrames = 60;

    public const string Gone = "An actor is gone, so nothing was loaded. Pick the actors again.";
    public const string NotReady = "An actor wasn't ready, so nothing was loaded. Make sure everyone is drawn, then try again.";
    public const string TheirActor = "Another GPose Together member controls one of these actors, so it can't be posed.";

    /// <summary>What a person's pose gives another body: as the pose library's defaults, every category but no scales, weapons or props.</summary>
    private static readonly ImportOptions Options = new() { LeftOut = [] };

    private sealed record Load(GroupPose Group, ActorId[] Actors, bool Move, bool Expressions, string Name);

    private Load? load;
    private int frames;

    public bool Running => load != null;

    /// <summary>What the last load did, or null.</summary>
    public string? Message { get; private set; }

    /// <summary>Why the last load failed, or null.</summary>
    public string? Problem { get; private set; }

    /// <summary>
    /// Starts a load of <paramref name="group"/> on <paramref name="actors"/>, one for each person in order, which the ticks finish; why not, or null.
    /// </summary>
    public string? Start(GroupPose group, IReadOnlyList<ActorId> actors, bool move, bool expressions, string name)
    {
        if (Running)
            return "Still loading a group pose.";
        Message = Problem = null;
        if (GroupAssignment.MissingText(group.People.Count - actors.Count) is { } missing)
            return missing;
        if (actors.Count > group.People.Count || actors.Distinct().Count() != actors.Count)
            return "Give one actor for each person.";
        if (game.Refusal is { } refused)
            return refused;
        if (Barred(actors) is { } barred)
            return barred;
        load = new Load(group, [.. actors], move, expressions, name);
        frames = 0;
        return null;
    }

    public void Tick()
    {
        if (load is not { } now)
            return;
        if (!game.InGPose)
        {
            Stop();
            return;
        }
        if (Barred(now.Actors) is { } barred)
        {
            Stop(barred);
            return;
        }
        // Everyone asked each time, so all are being copied.
        var ready = now.Actors.Count(game.PoseReady) == now.Actors.Length;
        var waiting = NotReady;
        if (ready && game.Refusal == null)
        {
            // Before anyone changes: a redraw may still bring the body, so it is waited for.
            if (Array.FindIndex(now.Actors, actor => !Usable(game.Body(actor))) is var bodiless and >= 0)
                waiting = Refused(bodiless, "it has no skeleton to pose");
            else if (TryApply(now))
                return;
        }
        if (++frames > WaitFrames)
            Stop(game.Refusal ?? waiting);
    }

    /// <summary>Tries the load once. True when it is over: everyone has their pose, or one never can and all are as they were.</summary>
    private bool TryApply(Load now)
    {
        var different = 0;
        string? refused = null;
        bool done;
        try
        {
            done = game.Joint(() => Apply(now, out different, out refused));
        }
        catch
        {
            // An error would come again every frame.
            Stop("Something went wrong, so nothing was loaded.");
            throw;
        }
        if (!done && refused == null)
            return false;
        Stop(refused);
        if (done)
            Message = $"Loaded {now.Name}." + different switch
            {
                0 => "",
                1 => " 1 actor has a different body, so contact may be off.",
                _ => $" {different} actors have different bodies, so contact may be off.",
            };
        return true;
    }

    /// <summary>Why the load ended without changing anyone, naming the actor by its number in the window.</summary>
    private static string Refused(int actor, string why) => $"Nothing was loaded. Actor {actor + 1}: {why}.";

    /// <summary>Whether the body has a partial with a rest pose, which a pose needs.</summary>
    private static bool Usable(Skeleton? body) => body?.Partials.Any(partial => partial is { Bones.Length: > 0, Description: not null }) == true;

    /// <summary>Stops a load under way, changing nothing.</summary>
    public void Stop(string? problem = null)
    {
        if (load == null)
            return;
        load = null;
        Problem = problem;
        game.StopWatching();
    }

    private string? Barred(IReadOnlyList<ActorId> actors) =>
        !actors.All(game.Tracked) ? Gone : actors.Any(game.Theirs) ? TheirActor : null;

    /// <summary>Every actor's pose and place, or false at the first that can't take its own, with why in <paramref name="refused"/> when it never can.</summary>
    private bool Apply(Load now, out int different, out string? refused)
    {
        different = 0;
        refused = null;
        // Read before anything moves.
        var stands = new GroupStand[now.Actors.Length];
        for (var i = 0; i < stands.Length; i++)
        {
            if (game.Stand(now.Actors[i]) is not { } stand)
                return false;
            stands[i] = stand;
        }
        var origin = GroupPlaces.Origin(stands[0]);
        for (var i = 0; i < stands.Length; i++)
        {
            if (game.Body(now.Actors[i]) is not { } body)
                return false;
            var person = now.Group.People[i];
            var (pose, options) = PoseOn(person, body, now.Expressions);
            if (person.Rests != null && pose.Every?.Contains(0) != true)
                different++;
            if (now.Move && GroupPlaces.Place(origin, person, stands[i]) is var place && !place.IsApproximately(stands[i].Drawn.Normalized()))
                pose = pose with { Model = place };
            var (retry, problem) = game.ApplyPose(now.Actors[i], pose, options);
            if (retry)
                return false;
            if (problem != null)
            {
                refused = Refused(i, problem);
                return false;
            }
        }
        return true;
    }

    /// <summary>
    /// The person's pose for an actor with <paramref name="body"/>: every position on the partials that rest as they did at the save, elsewhere only
    /// those the pose moved off the rest pose (<see cref="ImportChoice"/>). On the same body positions are on however many bones the pose moved,
    /// which the import alone would take for other proportions. The expression weights come only with the body and face they were made on, with
    /// the face's scales, which the sliders change too. Without <paramref name="expressions"/> the face and its weights stay as they are.
    /// </summary>
    public static (ScenePose Pose, ImportOptions Options) PoseOn(GroupPerson person, Skeleton body, bool expressions)
    {
        IReadOnlySet<int>? every = person.Rests is { } rests ? SceneLoads.Positions(rests, body.Rests()).Every : null;
        var same = every?.Contains(0) == true;
        var face = expressions && same && every!.Contains(SceneLoads.FacePartial);
        return (new ScenePose(expressions ? person.Pose : WithoutFace(person.Pose, body), null, face ? person.Expressions : null, every),
            Options with { Position = same ? true : null, ScaleOf = face ? new HashSet<int> { SceneLoads.FacePartial } : null });
    }

    /// <summary>The pose without the bones of the body's face partial; the head, which the body has too, and the hair stay.</summary>
    private static PoseFile WithoutFace(PoseFile pose, Skeleton body) => body.Partial(SceneLoads.FacePartial) is { } face
        ? pose with { Bones = pose.Bones.RemoveRange(face.Bones.Select(bone => bone.Name).Where(name => body.Partial(0)?.IndexOf(name) is not >= 0)) }
        : pose;
}
