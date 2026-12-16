using System.Text.Json.Nodes;
using InstantPose.Game;
using InstantPose.Windows;

namespace InstantPose.Together;

/// <summary>
/// The game side of GPose Together's synced actors (<see cref="IRemoteActorGame"/>, G4b). Another member's spawn is a clone of your GPose copy at
/// its spot without its look (<see cref="ActorSpawns.Clone"/>, as a scene load spawns one), named through the list's names, its look queued as a
/// <c>.chara</c> file is for a new spawn (<see cref="CharaApplies.Queue"/>), and frozen, made, kept and busy as a stand-in is
/// (<paramref name="standIns"/>). Your own spawn's record is its list name, whether a scene load named it as a player, and its drawn look as the
/// <c>.chara</c> export writes it (<see cref="CharaFileActions.Build"/>). <paramref name="standIn"/>: whether the actor at an index stands in for a
/// member (never synced as yours). Framework thread only.
/// </summary>
internal sealed class RemoteActorGame(PoseSession session, StandInGame standIns, CharaFileActions charas, Func<int, bool> standIn) : IRemoteActorGame
{
    public bool InGPose => standIns.InGPose;

    public bool Busy => standIns.Busy;

    public (StandInActor? Spawned, string? Problem) Clone()
    {
        var (view, problem) = session.Spawns.Clone(session.YourCopy.Index, copyPosition: true, copyLook: false);
        if (view == null)
            return (null, problem);
        // Keyed on the spawn's own record too: a new spawn in its slot at the same address isn't this one.
        return (new StandInActor(view.Actor.ObjectIndex, view.Actor.Address, session.Spawns.Instance(view.Actor.ObjectIndex)), null);
    }

    public bool Alive(StandInActor spawn) => standIns.Alive(spawn);

    public bool Ready(StandInActor spawn) => standIns.Ready(spawn);

    public void Name(StandInActor spawn, string name, bool player) => session.Names.Set(new ActorId(spawn.ObjectIndex, spawn.Address), name, player);

    public string? Look(StandInActor spawn, CharaFile look) => session.Charas.Queue(new LookActor(spawn.ObjectIndex, spawn.Address), look, NpcParts.All);

    public bool Dressing(StandInActor spawn) => session.Charas.Waiting(spawn.ObjectIndex) || session.Appearances.Redrawing(spawn.ObjectIndex) != null;

    public void Delete(StandInActor spawn) => standIns.Delete(spawn);

    public void KeepFrozen(StandInActor actor) => standIns.KeepFrozen(actor);

    public bool FreezeSettled(StandInActor actor) => standIns.FreezeSettled(actor);

    public bool BodyFinal(StandInActor actor) => standIns.BodyFinal(actor);

    public void Release(StandInActor actor) => standIns.Release(actor);

    // Who it is only: a spawn that can't be read for a moment (settling, a look or its colours going on) is no delete of it.
    public IEnumerable<int> OwnSpawns => session.Spawns.Views.Where(view => !standIn(view.Actor.ObjectIndex)).Select(view => (int)view.Actor.ObjectIndex);

    public JsonObject? OwnRecord(int objectIndex)
    {
        if (session.Spawns.Views.FirstOrDefault(view => view.Actor.ObjectIndex == objectIndex) is not { Stage: SpawnStage.Ready, Settled: true } view ||
            session.Tracker.Find(objectIndex) is not { } actor || actor.Address != view.Actor.Address || session.Charas.Waiting(objectIndex) ||
            charas.Build(objectIndex, out _) is not { } look)
            return null;
        var id = new ActorId(objectIndex, actor.Address);
        // The list's own name, never hidden here (the record is the member's to show or hide); else what the file calls it.
        return ActorRecords.Write(session.Names.Get(id) ?? look.Nickname ?? $"Actor {objectIndex}", session.Names.Player(id), look);
    }
}
