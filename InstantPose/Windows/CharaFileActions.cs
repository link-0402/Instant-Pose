using System.Numerics;
using System.Text;
using InstantPose.Game;
using InstantPose.Posing;

namespace InstantPose.Windows;

/// <summary>
/// The <c>.chara</c> file actions (p7-map row P7.7), shared by the Appearance window's File tab and the Bridge tool: a file read
/// (<see cref="CharaFiles.Read"/>), applied to a GPose actor or to a new spawn (<see cref="CharaApplies"/>), and a GPose actor's drawn look saved
/// as one, after Brio's <c>ActorAppearanceCapability</c> import and export and Ktisis's <c>EntityCharaConverter</c> (GPL-3.0). What an import
/// takes is remembered (Ktisis's <c>ImportCharaModes</c>), all by default, and so is the folder. An NPC from the library spawns as its own
/// actor through the same spawn queue, its look made a file (<see cref="SpawnNpc"/>). Framework thread only.
/// </summary>
internal sealed class CharaFileActions(PoseSession session, ActorRoster roster, Configuration config, Action save)
{
    /// <summary>What an import takes; saved.</summary>
    public NpcParts Parts
    {
        get => (NpcParts)config.CharaImportParts & NpcParts.All;
        set
        {
            if ((int)value == config.CharaImportParts)
                return;
            config.CharaImportParts = (int)(value & NpcParts.All);
            save();
        }
    }

    /// <summary>The folder a .chara file was last opened from or saved to, while it is there.</summary>
    public string? Folder => config.CharaFolder is { } folder && Directory.Exists(folder) ? folder : null;

    /// <summary>The file at the path, or null with why it can't be read. Any thread.</summary>
    public static CharaFile? Load(string path, out string? problem)
    {
        try
        {
            if (new FileInfo(path).Length > CharaFiles.MaximumBytes)
            {
                problem = $"The .chara file can't be read: it is larger than {CharaFiles.MaximumBytes / (1024 * 1024)} MB.";
                return null;
            }
            return CharaFiles.Read(File.ReadAllBytes(path), out problem);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            problem = $"Couldn't open the .chara file: {e.Message}";
            return null;
        }
    }

    /// <summary>Applies the file's <paramref name="parts"/> to the actor while the index still holds <paramref name="address"/>. Why not, or null.</summary>
    public string? Apply(int objectIndex, nint address, CharaFile file, NpcParts parts)
    {
        if (session.Appearances.Resolve(objectIndex).Actor is { } actor && actor.Address != address)
            return "The actor changed before the file was applied.";
        return session.Charas.Apply(objectIndex, file, parts).Problem;
    }

    /// <summary>
    /// Clones your GPose character with the New actor options and queues the file for the spawn, applied once it has settled. Refused first
    /// when the file has none of the parts. The spawn, or null with why.
    /// </summary>
    public (SpawnView? Spawned, string? Problem) Spawn(CharaFile file, NpcParts parts)
    {
        if (!session.GPose.IsGPosing)
            return (null, ActorSpawns.NotInGPose);
        if (CharaApply.Mask(parts, file) == LookFields.None && CharaApply.Held(parts, file).Count == 0)
            return (null, $"The file has none of {NpcApply.Describe(parts)}.");
        if (roster.Rows().FirstOrDefault(row => row.Kind == ActorKind.Yours) is not { } you)
            return (null, "Your character isn't loaded yet.");
        if (roster.Refusal(you, ActorAction.Clone) is { } refused)
            return (null, refused);
        var (spawned, problem) = roster.Clone(you.Index, roster.CopyPosition);
        if (spawned == null)
            return (null, problem);
        if (session.Charas.Queue(new LookActor(spawned.Actor.ObjectIndex, spawned.Actor.Address), file, parts) is { } why)
            return (spawned, why);
        return (spawned, null);
    }

    /// <summary>
    /// Spawns the NPC as its own actor: a clone of your GPose character at the New actor's position option, without your Glamourer state and Customize+ profile (as a scene load clones), named in the list after the NPC
    /// (<see cref="NpcCatalog.SpawnName"/>), and given every part of the NPC's look once it has settled, queued as a file
    /// (<see cref="NpcApply.File"/>) as a spawn from a file is. The spawn, or null with why.
    /// </summary>
    public (SpawnView? Spawned, string? Problem) SpawnNpc(NpcEntry npc)
    {
        if (!session.GPose.IsGPosing)
            return (null, ActorSpawns.NotInGPose);
        var rows = roster.Rows();
        if (rows.FirstOrDefault(row => row.Kind == ActorKind.Yours) is not { } you)
            return (null, "Your character isn't loaded yet.");
        if (roster.Refusal(you, ActorAction.Clone) is { } refused)
            return (null, refused);
        // Spawns the tracker hasn't seen yet aren't rows, but may have a list name already.
        var taken = rows.Select(row => row.Name)
            .Concat(session.Spawns.Views.Select(view => session.Names.Get(new ActorId(view.Actor.ObjectIndex, view.Actor.Address)) ?? view.Name)).ToList();
        var (spawned, problem) = session.Spawns.Clone(you.Index, roster.CopyPosition, false);
        if (spawned == null)
            return (null, problem);
        var actor = spawned.Actor;
        if (NpcCatalog.SpawnName(npc.Label, taken) is { } name)
            session.Names.Set(new ActorId(actor.ObjectIndex, actor.Address), name);
        return (spawned, session.Charas.Queue(new LookActor(actor.ObjectIndex, actor.Address), NpcApply.File(npc.Look), NpcParts.All, CharaApplies.NpcWhat));
    }

    /// <summary>
    /// The file an export of the actor writes: its drawn look, and every shader colour as read now when one is held on it (Brio writes them
    /// whenever its own are set); the nickname the actor's rename, else "Actor N", never its game name. With <paramref name="standIns"/> (a
    /// scene capture's read) a GPose Together stand-in following its source is read too (<see cref="ActorAppearances.ResolveRead"/>). Null with why.
    /// </summary>
    public CharaFile? Build(int objectIndex, out string? problem, bool standIns = false)
    {
        var appearances = session.Appearances;
        var (resolved, refused) = standIns ? appearances.ResolveRead(objectIndex) : appearances.Resolve(objectIndex);
        if (resolved is not { } actor)
        {
            problem = refused ?? "The actor is gone.";
            return null;
        }
        if (appearances.Redrawing(objectIndex) != null)
        {
            problem = "The actor is redrawing. Save again once it's done.";
            return null;
        }
        if (appearances.Read(objectIndex) is not { } read)
        {
            problem = "Couldn't read the actor's look. It may still be loading.";
            return null;
        }
        var colours = new Dictionary<HeldField, Vector4>();
        if ((session.Holds.HeldOn(objectIndex, actor.Address) & HeldFields.Shader) != 0 && session.Holds.Read(objectIndex) is { } held)
            foreach (var field in HeldLayout.In(HeldFields.Shader & held.Readable))
                colours[field] = held[field];
        problem = null;
        // Never a game name in the file (p8-map decision 9): the rename, else "Actor N".
        var row = roster.Row(objectIndex);
        return CharaFiles.From(read.Drawn.AsShown(), colours, SceneNames.ForIndex(row is { Renamed: true } ? row.Name : null, row?.GameName, objectIndex));
    }

    /// <summary>Saves the actor's look as a .chara file at the path, checked by reading it back first. Why not, or null.</summary>
    public string? Save(int objectIndex, string path, bool remember = true)
    {
        if (Build(objectIndex, out var problem) is not { } file)
            return problem;
        string text;
        try
        {
            text = CharaFiles.Write(file);
        }
        catch (ArgumentException e)
        {
            // A number JSON can't hold (a transparency that isn't finite).
            return $"Not saved: couldn't write the look ({e.Message}).";
        }
        if (CharaFiles.Read(Encoding.UTF8.GetBytes(text), out var unreadable) == null)
            return $"Not saved: the file wouldn't load back correctly. {unreadable}";
        try
        {
            PoseFiles.Save(path, new UTF8Encoding(false).GetBytes(text));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return $"Couldn't save the .chara file: {e.Message}";
        }
        if (remember)
            Remember(path);
        return null;
    }

    /// <summary>Keeps the file's folder as the one the next dialog opens in.</summary>
    public void Remember(string path)
    {
        if (Path.GetDirectoryName(path) is { Length: > 0 } folder && folder != config.CharaFolder)
        {
            config.CharaFolder = folder;
            save();
        }
    }
}
