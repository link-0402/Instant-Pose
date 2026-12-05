using System.Numerics;
using System.Text;
using InstantPose.Game;

namespace InstantPose.Windows;

/// <summary>
/// The <c>.chara</c> file actions (p7-map row P7.7), shared by the Appearance tab's File section and the Bridge tool: a file read
/// (<see cref="CharaFiles.Read"/>), applied to a GPose actor or to a new spawn (<see cref="CharaApplies"/>), and a GPose actor's drawn look saved
/// as one, after Brio's <c>ActorAppearanceCapability</c> import and export and Ktisis's <c>EntityCharaConverter</c> (GPL-3.0). What an import
/// takes is remembered (Ktisis's <c>ImportCharaModes</c>), all by default, and so is the folder. Framework thread only.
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
            problem = $"The .chara file can't be opened: {e.Message}";
            return null;
        }
    }

    /// <summary>Applies the file's <paramref name="parts"/> to the actor while the index still holds <paramref name="address"/>. Why not, or null.</summary>
    public string? Apply(int objectIndex, nint address, CharaFile file, NpcParts parts)
    {
        if (session.Appearances.Resolve(objectIndex).Actor is { } actor && actor.Address != address)
            return $"Actor {objectIndex} changed before the file went on.";
        return session.Charas.Apply(objectIndex, file, parts).Problem;
    }

    /// <summary>
    /// Clones your GPose character with the New actor options and queues the file for the spawn, applied once it has settled. Refused first
    /// when the file has none of the parts. The spawn, or null with why.
    /// </summary>
    public (SpawnView? Spawned, string? Problem) Spawn(CharaFile file, NpcParts parts)
    {
        if (!session.GPose.IsGPosing)
            return (null, "Spawning needs GPose.");
        if (CharaApply.Mask(parts, file) == LookFields.None && CharaApply.Held(parts, file).Count == 0)
            return (null, $"The file has none of {NpcApply.Describe(parts)}.");
        if (roster.Rows().FirstOrDefault(row => row.Kind == ActorKind.Yours) is not { } you)
            return (null, "Your GPose character isn't tracked.");
        if (roster.Refusal(you, ActorAction.Clone) is { } refused)
            return (null, refused);
        var (spawned, problem) = roster.Clone(you.Index, roster.ReserveCompanion, roster.CopyPosition);
        if (spawned == null)
            return (null, problem);
        if (session.Charas.Queue(new LookActor(spawned.Actor.ObjectIndex, spawned.Actor.Address), file, parts) is { } why)
            return (spawned, why);
        return (spawned, null);
    }

    /// <summary>
    /// The file an export of the actor writes: its drawn look, and every shader colour as read now when one is held on it (Brio writes them
    /// whenever its own are set); the nickname the actor's rename, else "Actor N", never its game name. Null with why.
    /// </summary>
    public CharaFile? Build(int objectIndex, out string? problem)
    {
        var appearances = session.Appearances;
        var (resolved, refused) = appearances.Resolve(objectIndex);
        if (resolved is not { } actor)
        {
            problem = refused ?? $"Actor {objectIndex} isn't tracked.";
            return null;
        }
        if (appearances.Redrawing(objectIndex) != null)
        {
            problem = $"Actor {objectIndex} is being redrawn; save once it is drawn.";
            return null;
        }
        if (appearances.Read(objectIndex) is not { } read)
        {
            problem = $"The look of actor {objectIndex} can't be read (isn't it drawn yet?).";
            return null;
        }
        var colours = new Dictionary<HeldField, Vector4>();
        if ((session.Holds.HeldOn(objectIndex, actor.Address) & HeldFields.Shader) != 0 && session.Holds.Read(objectIndex) is { } held)
            foreach (var field in HeldLayout.In(HeldFields.Shader & held.Readable))
                colours[field] = held[field];
        problem = null;
        // Never a game name in the file (p8-map decision 9): the rename, else "Actor N".
        var row = roster.Row(objectIndex);
        return CharaFiles.From(read.Drawn, colours, SceneNames.ForIndex(row is { Renamed: true } ? row.Name : null, row?.GameName, objectIndex));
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
            return $"Not saved: the look can't be written ({e.Message}).";
        }
        if (CharaFiles.Read(Encoding.UTF8.GetBytes(text), out var unreadable) == null)
            return $"Not saved: the file written would not read back. {unreadable}";
        try
        {
            File.WriteAllText(path, text, new UTF8Encoding(false));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return $"The .chara file can't be saved: {e.Message}";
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
