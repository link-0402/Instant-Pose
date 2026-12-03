using System.Numerics;
using InstantPose.Posing;

namespace InstantPose.Game;

/// <summary>The parts a gaze aims, Brio's <c>LookAtTargetType</c> (<c>Game/Actor/ActorLookAtService.cs</c>, GPL-3.0): the body (the back), the head and the eyes.</summary>
[Flags]
internal enum GazeParts
{
    None = 0,
    Body = 1,
    Head = 2,
    Eyes = 4,
    All = Body | Head | Eyes,
}

/// <summary>What a gaze looks at: nothing of ours (the game's own look-at), the camera, a fixed spot in the world, or another actor.</summary>
internal enum GazeMode
{
    None,
    Camera,
    Position,
    Actor,
}

/// <summary>
/// One actor's gaze: the parts it aims and what at, the spot in the world for <see cref="GazeMode.Position"/> and the actor looked at for
/// <see cref="GazeMode.Actor"/>. One with no part or no mode is kept (the section shows it) but aims nothing.
/// </summary>
internal sealed record ActorGaze(GazeParts Parts, GazeMode Mode, Vector3 Position = default, ActorId? Target = null)
{
    public bool Active => Parts != GazeParts.None && Mode != GazeMode.None;
}

/// <summary>A gaze worked out for this frame: the actor at the index aims these parts at this spot in the world.</summary>
internal readonly record struct GazeAim(int ObjectIndex, GazeParts Parts, Vector3 Point);

/// <summary>What the gazes need from the game (<c>GazeHook</c>). Framework thread only, but for what the hook's detour reads from <see cref="Publish"/>.</summary>
internal interface IGazeGame
{
    bool InGPose { get; }

    /// <summary>Why gaze is off, or null: the look-at hook or the look-at function wasn't found.</summary>
    string? HookProblem { get; }

    /// <summary>Whether a tracked actor sits at the index with this address.</summary>
    bool Tracked(ActorId actor);

    /// <summary>Why the actor's own gaze can't be set, or null (Brio offers it on player characters and battle NPCs only).</summary>
    string? Refusal(ActorId actor);

    /// <summary>The camera's place in the world now, or null without one.</summary>
    Vector3? CameraPosition { get; }

    /// <summary>Where another actor is looked at (<see cref="GazeRules.AimPoint"/>), or null when it can't be read.</summary>
    Vector3? AimPoint(ActorId actor);

    /// <summary>The aims the hook's detour uses from now on, by character address; never changed after this call.</summary>
    void Publish(IReadOnlyDictionary<nint, GazeAim> aims);
}

/// <summary>
/// The look-at editor's state: a gaze per tracked GPose actor (yours, our spawns, another tool's; the game side allows player characters and battle NPCs), by object index and address,
/// for one GPose session. Brio's design (<c>Game/Actor/ActorLookAtService.cs</c> and <c>UI/Widgets/Actor/ActorDynamicPoseWidget.cs</c>,
/// GPL-3.0): body, head and eyes each on or off, aimed at the camera or a spot; the actor mode is Ktisis's
/// (<c>Interface/Editor/Popup/ActorGazeTargetPopup.cs</c>, GPL-3.0: any other actor of the scene), aimed here at the other actor's eyes by
/// position rather than through <c>SetTargetId</c>. Each tick (<see cref="Step"/>) every active gaze whose actor (and target) is still tracked
/// is worked out to a spot and the lot published to the hook; with none, the hook gets an empty set and passes straight through. A gaze goes
/// when its actor goes (<see cref="ForgetActor"/>), and so does one that looked at that actor; all go when GPose ends (<see cref="Clear()"/>).
/// No game access: the offline tests compile this file.
/// </summary>
internal sealed class ActorGazes(IGazeGame game)
{
    private static readonly IReadOnlyDictionary<nint, GazeAim> NoAims = new Dictionary<nint, GazeAim>();

    private readonly SortedDictionary<int, (nint Address, ActorGaze Gaze)> gazes = [];
    private IReadOnlyDictionary<nint, GazeAim> aims = NoAims;

    /// <summary>Goes up on every change to a gaze.</summary>
    public int Version { get; private set; }

    /// <summary>The gazes kept, active or not.</summary>
    public int Count => gazes.Count;

    /// <summary>The aims last published to the hook, by character address.</summary>
    public IReadOnlyDictionary<nint, GazeAim> Aims => aims;

    /// <summary>Every gaze kept, by object index.</summary>
    public IEnumerable<(ActorId Actor, ActorGaze Gaze)> All => gazes.Select(pair => (new ActorId(pair.Key, pair.Value.Address), pair.Value.Gaze));

    /// <summary>The actor's gaze, or null for none.</summary>
    public ActorGaze? Get(ActorId actor) => gazes.TryGetValue(actor.ObjectIndex, out var kept) && kept.Address == actor.Address ? kept.Gaze : null;

    /// <summary>Where the actor aimed as last published, or null when it aims nothing this frame.</summary>
    public GazeAim? AimOf(ActorId actor) => aims.TryGetValue(actor.Address, out var aim) && aim.ObjectIndex == actor.ObjectIndex ? aim : null;

    /// <summary>Why the actor's gaze can't be set now, or null.</summary>
    public string? Refusal(ActorId actor)
    {
        if (game.HookProblem is { } problem)
            return $"Gaze is off: the game's look-at couldn't be hooked ({problem}).";
        if (!game.InGPose)
            return "Gaze works in GPose only.";
        if (!game.Tracked(actor))
            return $"Object {actor.ObjectIndex} isn't a tracked actor.";
        return game.Refusal(actor);
    }

    /// <summary>Gives the actor this gaze, replacing its old one; why not, or null. A gaze with no part or no mode is kept but aims nothing.</summary>
    public string? Set(ActorId actor, ActorGaze gaze)
    {
        if (Refusal(actor) is { } refused)
            return refused;
        if ((gaze.Parts & ~GazeParts.All) != 0 || !Enum.IsDefined(gaze.Mode))
            return "That isn't a gaze Instant Pose knows.";
        if (gaze.Mode == GazeMode.Position && !(float.IsFinite(gaze.Position.X) && float.IsFinite(gaze.Position.Y) && float.IsFinite(gaze.Position.Z)))
            return "The spot to look at isn't a number.";
        if (gaze.Mode == GazeMode.Actor)
        {
            if (gaze.Target is not { } target)
                return "Pick the actor to look at.";
            if (target.ObjectIndex == actor.ObjectIndex)
                return "An actor can't look at itself.";
            if (!game.Tracked(target))
                return $"Object {target.ObjectIndex} isn't a tracked actor.";
        }
        if (Get(actor) == gaze)
            return null;
        gazes[actor.ObjectIndex] = (actor.Address, gaze);
        Version++;
        return null;
    }

    /// <summary>The actor's gaze goes: the game aims its parts again. Whether it had one.</summary>
    public bool Clear(ActorId actor)
    {
        if (Get(actor) == null)
            return false;
        gazes.Remove(actor.ObjectIndex);
        Version++;
        Republish();
        return true;
    }

    /// <summary>
    /// The tracker dropped the actor at the index: its gaze goes, and so does every gaze that looked at it. The game hands the slot out again at
    /// the same address, so only this keeps the next actor there from taking them over.
    /// </summary>
    public void ForgetActor(int objectIndex)
    {
        var gone = gazes.Where(pair => pair.Key == objectIndex || pair.Value.Gaze.Target?.ObjectIndex == objectIndex).Select(pair => pair.Key).ToList();
        if (gone.Count == 0)
            return;
        foreach (var index in gone)
            gazes.Remove(index);
        Version++;
        Republish();
    }

    /// <summary>Every gaze goes, as when GPose ends or the plugin unloads; the hook passes through from now on.</summary>
    public void Clear()
    {
        if (gazes.Count > 0)
        {
            gazes.Clear();
            Version++;
        }
        Publish(NoAims);
    }

    /// <summary>Once a tick, after the tracker: each active gaze worked out to a spot and the lot published. Nothing outside GPose or without the hook.</summary>
    public void Step()
    {
        if (gazes.Count == 0 || !game.InGPose || game.HookProblem != null)
        {
            Publish(NoAims);
            return;
        }
        Dictionary<nint, GazeAim>? next = null;
        Vector3? camera = null;
        var cameraRead = false;
        foreach (var (index, (address, gaze)) in gazes)
        {
            if (!gaze.Active || !game.Tracked(new ActorId(index, address)))
                continue;
            Vector3? point;
            switch (gaze.Mode)
            {
                case GazeMode.Camera:
                    if (!cameraRead)
                    {
                        camera = game.CameraPosition;
                        cameraRead = true;
                    }
                    point = camera;
                    break;
                case GazeMode.Position:
                    point = gaze.Position;
                    break;
                case GazeMode.Actor:
                    point = gaze.Target is { } target && game.Tracked(target) ? game.AimPoint(target) : null;
                    break;
                default:
                    point = null;
                    break;
            }
            if (point is { } spot)
                (next ??= [])[address] = new GazeAim(index, gaze.Parts, spot);
        }
        Publish(next ?? NoAims);
    }

    /// <summary>
    /// The hook's choice for one look-at container: the aim of its owner (the character at <paramref name="owner"/>, object
    /// <paramref name="ownerIndex"/>), or null to let the game alone: nothing published, not in GPose, or the owner not one aimed this frame.
    /// </summary>
    public static GazeAim? For(IReadOnlyDictionary<nint, GazeAim> aims, bool gposing, nint owner, int ownerIndex)
    {
        if (aims.Count == 0 || !gposing || owner == 0)
            return null;
        return aims.TryGetValue(owner, out var aim) && aim.ObjectIndex == ownerIndex ? aim : null;
    }

    // The aims without the gazes that went, published at once: the hook mustn't aim at an actor that went until the next tick.
    private void Republish()
    {
        if (aims.Count == 0)
            return;
        var kept = aims.Where(pair => gazes.TryGetValue(pair.Value.ObjectIndex, out var gaze) && gaze.Address == pair.Key && gaze.Gaze.Active)
            .ToDictionary(pair => pair.Key, pair => pair.Value);
        Publish(kept.Count == 0 ? NoAims : kept);
    }

    private void Publish(IReadOnlyDictionary<nint, GazeAim> next)
    {
        if (next.Count == 0 && aims.Count == 0)
            return;
        aims = next;
        game.Publish(next);
    }
}

/// <summary>The gaze's rules that need no game: the bones each part turns, where another actor is looked at, and the spot ahead of an actor.</summary>
internal static class GazeRules
{
    /// <summary>How high above an actor's feet its eyes are taken to be when its eyes and head can't be read (a typical adult's, in metres).</summary>
    public const float EyeHeight = 1.5f;

    /// <summary>
    /// The bones the game's look-at turns, part by part: the skeleton's <c>.skp</c> look-at groups, backbone (<c>j_sebo_c</c>), base
    /// (<c>j_kubi</c>, <c>j_kao</c>) and eyes (<c>j_f_eye_r</c>, <c>j_f_eye_l</c>), read on every race checked (vault, Spawning and Look-At).
    /// Which part drives which group is taken from their order (body, head, eyes), not measured.
    /// </summary>
    public static readonly (GazeParts Part, string[] Bones)[] Turned =
    [
        (GazeParts.Body, ["j_sebo_c"]),
        (GazeParts.Head, ["j_kubi", "j_kao"]),
        (GazeParts.Eyes, ["j_f_eye_l", "j_f_eye_r"]),
    ];

    /// <summary>
    /// The edited bones a gaze on <paramref name="parts"/> also turns, in <see cref="Turned"/>'s order. The game's look-at and Instant Pose's
    /// writer both change them each frame; which comes last isn't measured yet (the posing window says so where they meet).
    /// </summary>
    public static string[] Overlap(GazeParts parts, IEnumerable<string> editedBones)
    {
        var edited = editedBones as ISet<string> ?? new HashSet<string>(editedBones, StringComparer.Ordinal);
        return [.. Turned.Where(group => (parts & group.Part) != 0).SelectMany(group => group.Bones).Where(edited.Contains)];
    }

    /// <summary><see cref="Overlap"/> for the actor's body edits in an <see cref="EditStore"/> snapshot.</summary>
    public static string[] Overlap(GazeParts parts, BoneEdit[] edits, int objectIndex)
    {
        if (parts == GazeParts.None)
            return [];
        var bones = new HashSet<string>(StringComparer.Ordinal);
        foreach (var edit in EditStore.ActorEdits(edits, objectIndex))
            if (edit.Key.Slot == SkeletonSlot.Body)
                bones.Add(edit.Key.Bone);
        return Overlap(parts, bones);
    }

    /// <summary>
    /// Where another actor is looked at: between its eyes when both are read, else its head bone, else <see cref="EyeHeight"/> above its feet.
    /// Ktisis aims at the other actor through its target (<c>Scene/Entities/Game/ActorEntity.cs</c>, <c>SetActorGazeTarget</c>, GPL-3.0); here
    /// the spot is worked out each tick, so the game's target is never changed.
    /// </summary>
    public static Vector3 AimPoint(Vector3? leftEye, Vector3? rightEye, Vector3? head, Vector3 feet) =>
        leftEye is { } left && rightEye is { } right ? (left + right) / 2
        : head ?? feet + new Vector3(0, EyeHeight, 0);

    /// <summary>A spot <paramref name="metres"/> ahead of <paramref name="eyes"/> along the actor's facing (model +Z turned by <paramref name="facing"/>), level with them.</summary>
    public static Vector3 Ahead(Vector3 eyes, Quaternion facing, float metres = 1)
    {
        var forward = Vector3.Transform(Vector3.UnitZ, facing);
        forward.Y = 0;
        forward = forward.LengthSquared() > 1e-8f ? Vector3.Normalize(forward) : Vector3.UnitZ;
        return eyes + forward * metres;
    }

    /// <summary>The parts as words: "eyes, head and body", "nothing".</summary>
    public static string Describe(GazeParts parts)
    {
        var words = new List<string>(3);
        if ((parts & GazeParts.Eyes) != 0)
            words.Add("eyes");
        if ((parts & GazeParts.Head) != 0)
            words.Add("head");
        if ((parts & GazeParts.Body) != 0)
            words.Add("body");
        return words.Count switch
        {
            0 => "nothing",
            1 => words[0],
            _ => $"{string.Join(", ", words.Take(words.Count - 1))} and {words[^1]}",
        };
    }
}
