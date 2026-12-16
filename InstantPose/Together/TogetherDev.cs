using System.Numerics;
using System.Text;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Plugin.Services;
using InstantPose.Game;
using InstantPose.Posing;
using InstantPose.Windows;

namespace InstantPose.Together;

/// <summary>
/// GPose Together's dev entries shared by <c>/ipose together</c> and the Bridge's <c>instantpose_together</c> tool (gpose-together-map section
/// 3.11): the stand-ins' manual map, and the ghost member for testing them on one client. A ghost lobby runs on a <see cref="LoopbackRelay"/> of
/// its own: while one is open the session connects there (<see cref="Connect"/>), and any real create or join ends it first
/// (<see cref="EndGhost"/>), so a real lobby never lands on it. The ghost claims a player character from the world, picked by its object index
/// (1 to 199) or its name; you join as <paramref name="identity"/> says (null before login). The ghost also makes spawns of its own (G4b), each
/// with a look read from a <c>.chara</c> file or from a GPose actor here (<paramref name="charas"/>), and poses or deletes them. Framework thread only.
/// </summary>
internal sealed class TogetherDev(StandIns standIns, StandInGame standInGame, IObjectTable objects, Func<TogetherIdentity?> identity, CharaFileActions charas)
    : IDisposable
{
    private LoopbackRelay? relay;

    public TogetherSession Session { get; set; } = null!;

    public StandIns StandIns => standIns;

    public StandInGame Game => standInGame;

    public TogetherGhost? Ghost { get; private set; }

    /// <summary>Other members' spawns made here (G4b).</summary>
    public RemoteActors? Actors { get; set; }

    /// <summary>Whether the session's lobby is a ghost lobby, on the loopback relay.</summary>
    public bool GhostLobby => relay != null;

    /// <summary>The session's transport to a ghost lobby, or null for the real relay.</summary>
    public ITransport? Connect(string lobbyId) => relay?.Connect(lobbyId);

    /// <summary>
    /// A ghost lobby made with you in it (any lobby you are in is left first), and a ghost member claiming the player character at
    /// <paramref name="objectIndex"/>, or the first one named <paramref name="name"/>. The reply line.
    /// </summary>
    public string StartGhost(int? objectIndex, string? name)
    {
        if (identity() is not { } me)
            return "Log in first.";
        if (FindCharacter(objectIndex, name) is not { } claimed)
            return objectIndex is { } index ? $"No other player character is at object {index} (1 to 199)." : $"No other player character named {name} is nearby.";
        EndGhost();
        Session.Leave();
        relay = new LoopbackRelay();
        Session.Create(me);
        Ghost = new TogetherGhost(relay.Connect(Session.LobbyId!), LobbyCode.Parse(Session.Code)!, new HelloPayload(me.Plugin, claimed.Name, claimed.World));
        return $"Ghost lobby {Session.Code} made: a ghost member claims {claimed.Name} ({claimed.World}) from object {claimed.Index}. Enter GPose for its stand-in.";
    }

    /// <summary>
    /// The ghost sends a pose, for its character or its spawn <paramref name="actor"/>: <paramref name="text"/> is a pose file's JSON, or its
    /// full path. The reply line.
    /// </summary>
    public string GhostPose(string text, Guid? actor = null)
    {
        if (Ghost == null)
            return "No ghost: start one with /ipose together ghost start <index or name>.";
        if (NotGhostActor(actor) is { } refused)
            return refused;
        PoseFile pose;
        try
        {
            var trimmed = text.Trim();
            var bytes = trimmed.StartsWith('{') ? Encoding.UTF8.GetBytes(trimmed) : File.ReadAllBytes(trimmed.Trim('"'));
            pose = PoseFiles.Parse(bytes);
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return $"The pose couldn't be read: {error.Message}";
        }
        var bones = Ghost.Pose(pose, actor);
        return bones > 0 ? $"The ghost sent a pose of {bones} bones {(actor is { } spawn ? $"for its spawn {spawn:D}" : $"as {Ghost.Hello.Name}")}." : "The pose holds no bones: nothing sent.";
    }

    /// <summary>The ghost sends a model transform, for its character or its spawn <paramref name="actor"/>: world position and yaw in degrees. The reply line.</summary>
    public string GhostModel(Vector3 position, float yawDegrees, Guid? actor = null)
    {
        if (Ghost == null)
            return "No ghost: start one with /ipose together ghost start <index or name>.";
        if (NotGhostActor(actor) is { } refused)
            return refused;
        Ghost.Model(position, yawDegrees, actor);
        return $"The ghost sent a model transform: {position.X:0.###}, {position.Y:0.###}, {position.Z:0.###}, yaw {yawDegrees:0.#}°.";
    }

    // Only the ghost's own spawns: an id it didn't make is refused rather than sent.
    private string? NotGhostActor(Guid? actor) =>
        actor is { } id && !Ghost!.Actors.Contains(id) ? $"The ghost made no spawn {id:D}: nothing sent." : null;

    /// <summary>
    /// The ghost makes a spawn (or changes its spawn <paramref name="actor"/>) named <paramref name="name"/>, a player's name when
    /// <paramref name="player"/>, its look the <c>.chara</c> file at <paramref name="path"/> or the drawn look of the GPose actor at
    /// <paramref name="objectIndex"/>. The spawn's id, or null with why not.
    /// </summary>
    public (Guid? Id, string Message) GhostActor(string name, string? path, int? objectIndex, bool player, Guid? actor = null)
    {
        if (Ghost == null)
            return (null, "No ghost: start one with /ipose together ghost start <index or name>.");
        if (Ghost.Member == 0)
            return (null, "The ghost hasn't been welcomed into the lobby yet: try again in a moment.");
        string? problem;
        var look = path != null ? CharaFileActions.Load(path.Trim().Trim('"'), out problem)
            : objectIndex is { } index ? charas.Build(index, out problem, standIns: true)
            : throw new ArgumentException("Give a .chara path or an object index for the look.");
        if (look == null)
            return (null, problem ?? "The look couldn't be read.");
        if (ActorRecords.Write(name, player, look) is not { } record || ActorRecords.Read(record, out problem) == null)
            return (null, $"The spawn's record couldn't be made: {problem ?? "its look can't be written"}.");
        if (actor is { } known && !Ghost.Actors.Contains(known))
            return (null, $"The ghost made no spawn {known:D}.");
        var id = Ghost.Actor(record, actor);
        return (id, $"The ghost {(actor == null ? "made" : "changed")} its spawn {id:D} ({name}).");
    }

    /// <summary>The ghost deletes its spawn. The reply line.</summary>
    public string GhostActorDelete(Guid actor)
    {
        if (Ghost == null)
            return "No ghost: start one with /ipose together ghost start <index or name>.";
        return Ghost.ActorDelete(actor) ? $"The ghost deleted its spawn {actor:D}." : $"The ghost made no spawn {actor:D}.";
    }

    /// <summary>The ghost leaves the lobby (you stay in it, alone). The reply line.</summary>
    public string GhostLeave()
    {
        if (Ghost == null)
            return "No ghost to leave.";
        Ghost.Leave();
        Ghost.Dispose();
        Ghost = null;
        return "The ghost left the lobby.";
    }

    /// <summary>The ghost and its lobby gone: you leave it too, and the next create or join goes to the real relay.</summary>
    public void EndGhost()
    {
        if (relay == null)
            return;
        Session.Leave();
        Ghost?.Dispose();
        Ghost = null;
        relay = null;
    }

    /// <summary><c>map &lt;member&gt; &lt;index&gt;</c> or <c>map &lt;member&gt; auto</c>. The reply line.</summary>
    public string Map(int member, string target)
    {
        if (target.Equals("auto", StringComparison.OrdinalIgnoreCase))
            return standIns.Auto(member) ?? $"Member {member} is back on the automatic stand-in.";
        if (!int.TryParse(target, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var objectIndex))
            return "Give an object index (202 to 439) or auto.";
        return standIns.Map(member, objectIndex) ?? $"Member {member} is mapped to the actor at {objectIndex}.";
    }

    /// <summary>Each other member's stand-in, for the status line.</summary>
    public string StandInLine()
    {
        var statuses = standIns.Statuses;
        var line = statuses.Count > 0 ? $" Stand-ins: {string.Join(", ", statuses.Select(status => $"{status.Member} {status.Name}: {status.Text}"))}." : "";
        if (standInGame.HiddenCount > 0)
            line += $" {standInGame.HiddenCount} hidden.";
        if (Actors is { Count: > 0 } actors)
            line += $" Members' spawns: {string.Join(", ", actors.Statuses.Select(actor => $"{actor.Creator} {actor.Name}: {actor.Stage}{(actor.ObjectIndex is { } index ? $" at {index}" : "")}"))}.";
        if (Ghost != null)
            line += $" Ghost: {Ghost.Hello.Name} ({Ghost.Hello.World}){(Ghost.Joined ? "" : ", gone")}.";
        return line;
    }

    /// <summary>Once a tick, after the session's: the ghost reads what it was sent.</summary>
    public void Tick() => Ghost?.Pump();

    /// <summary>A player character from the world (1 to 199) by index, or the first by name: its index, name and home world.</summary>
    private (int Index, string Name, uint World)? FindCharacter(int? objectIndex, string? name)
    {
        for (var index = 1; index < GPoseIndices.First - 1; index++)
        {
            if (objectIndex is { } wanted && index != wanted)
                continue;
            if (objects[index] is IPlayerCharacter pc && (objectIndex != null || string.Equals(pc.Name.TextValue, name, StringComparison.OrdinalIgnoreCase)))
                return (index, pc.Name.TextValue, pc.HomeWorld.RowId);
        }
        return null;
    }

    public void Dispose()
    {
        Ghost?.Dispose();
        Ghost = null;
        relay = null;
    }
}
