using System.Numerics;
using System.Text;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Plugin.Services;
using InstantPose.Game;
using InstantPose.Posing;

namespace InstantPose.Together;

/// <summary>
/// GPose Together's dev entries shared by <c>/ipose together</c> and the Bridge's <c>instantpose_together</c> tool (gpose-together-map section
/// 3.11): the stand-ins' manual map, and the ghost member for testing them on one client. A ghost lobby runs on a <see cref="LoopbackRelay"/> of
/// its own: while one is open the session connects there (<see cref="Connect"/>), and any real create or join ends it first
/// (<see cref="EndGhost"/>), so a real lobby never lands on it. The ghost claims a player character from the world, picked by its object index
/// (1 to 199) or its name; you join as <paramref name="identity"/> says (null before login). Framework thread only.
/// </summary>
internal sealed class TogetherDev(StandIns standIns, StandInGame standInGame, IObjectTable objects, Func<TogetherIdentity?> identity) : IDisposable
{
    private LoopbackRelay? relay;

    public TogetherSession Session { get; set; } = null!;

    public StandIns StandIns => standIns;

    public StandInGame Game => standInGame;

    public TogetherGhost? Ghost { get; private set; }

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

    /// <summary>The ghost sends a pose: <paramref name="text"/> is a pose file's JSON, or its full path. The reply line.</summary>
    public string GhostPose(string text)
    {
        if (Ghost == null)
            return "No ghost: start one with /ipose together ghost start <index or name>.";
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
        var bones = Ghost.Pose(pose);
        return bones > 0 ? $"The ghost sent a pose of {bones} bones as {Ghost.Hello.Name}." : "The pose holds no bones: nothing sent.";
    }

    /// <summary>The ghost sends a model transform: world position and yaw in degrees. The reply line.</summary>
    public string GhostModel(Vector3 position, float yawDegrees)
    {
        if (Ghost == null)
            return "No ghost: start one with /ipose together ghost start <index or name>.";
        Ghost.Model(position, yawDegrees);
        return $"The ghost sent a model transform: {position.X:0.###}, {position.Y:0.###}, {position.Z:0.###}, yaw {yawDegrees:0.#}°.";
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
