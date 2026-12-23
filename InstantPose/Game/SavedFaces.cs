using System.Text.Json;
using System.Text.Json.Nodes;
using InstantPose.Posing;

namespace InstantPose.Game;

/// <summary>
/// Your saved expressions, in their own file in the plugin's config folder (<see cref="FileName"/>, the shape of <see cref="NamedFaceFiles"/>), kept
/// as <see cref="LightSetupStore"/> keeps your lighting setups: written atomically on every saved change (<see cref="PoseFiles.Save"/>); a change made
/// without <c>persist</c> (the Bridge tool's) goes to a copy that holds until <see cref="DropUnsaved"/> or the next saved change, so a test never
/// writes the file; a file that didn't read whole is copied to the first free of <c>.bak</c>, <c>.1.bak</c>... before anything is written over it.
/// A saved change goes on top of what another game client saved meanwhile (<see cref="SharedFile"/>). Without a folder they are kept in memory
/// only. Framework thread only. No game access: the offline tests compile this file.
/// </summary>
internal sealed class SavedFaceStore
{
    public const string FileName = "Expressions.json";
    public const string Taken = "Another saved expression has this name.";
    public const string NoFace = "That saved expression doesn't exist.";

    private readonly string? path;
    private readonly SharedFile? shared;
    private readonly Action<string>? warn;
    private List<NamedFace> saved = [];
    private List<NamedFace>? unsaved;
    // The file didn't read whole and isn't backed up yet: nothing is written over it until it is.
    private bool backupOwed;

    /// <param name="folder">The plugin's config folder; null keeps the expressions in memory only.</param>
    /// <param name="warn">Gets a file that couldn't be read whole (kept as a backup) or written.</param>
    public SavedFaceStore(string? folder, Action<string>? warn = null)
    {
        this.warn = warn;
        if (folder == null)
            return;
        path = Path.Combine(folder, FileName);
        shared = new SharedFile(path);
        Load();
    }

    /// <summary><see cref="Load"/> again, and what it had to say.</summary>
    private string? Reload()
    {
        Problem = null;
        Load();
        return Problem;
    }

    /// <summary>Reads the saved expressions from the file; one that can't be read leaves them as they were.</summary>
    private void Load()
    {
        var before = saved;
        saved = [];
        try
        {
            shared!.Seen();
            if (!File.Exists(path))
                return;
            (saved, var skipped) = NamedFaceFiles.Parse(JsonNode.Parse(File.ReadAllBytes(path)));
            if (skipped > 0)
                Unread($"Some saved expressions couldn't be read and were skipped ({skipped})");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidDataException or InvalidOperationException or ArgumentException)
        {
            saved = before;
            Unread($"The saved expressions couldn't be read ({e.Message})");
        }
    }

    /// <summary>For the panel: why the file didn't read whole or the expressions aren't being saved to it. Null when all is well.</summary>
    public string? Problem { get; private set; }

    /// <summary>The expressions in the order first saved: the saved ones, or the Bridge tool's changes to them until <see cref="DropUnsaved"/>.</summary>
    public IReadOnlyList<NamedFace> Faces => unsaved ?? saved;

    /// <summary>Whether the expressions shown are the Bridge tool's unsaved copy.</summary>
    public bool Unsaved => unsaved != null;

    /// <summary>The expression of this name, trimmed, case ignored, or null.</summary>
    public NamedFace? Named(string name) => Faces.FirstOrDefault(face => Same(face.Name, name));

    /// <summary>
    /// Keeps <paramref name="face"/> under its name, trimmed: one of the same name (case ignored) is replaced where it stands, else it goes last.
    /// Saved to the file with <paramref name="persist"/> (the unsaved copy dropped), else to the unsaved copy. Why not, or null.
    /// </summary>
    public string? Save(NamedFace face, bool persist = true)
    {
        if (NamedFaceFiles.Problem(face) is { } refused)
            return refused;
        var list = Target(persist);
        var kept = face with { Name = face.Name.Trim() };
        var at = list.FindIndex(item => Same(item.Name, kept.Name));
        // Another game client renamed the one this was to replace: that one keeps the id.
        if (list.Where((_, index) => index != at).Any(item => item.Id == kept.Id))
            kept = kept with { Id = $"own-{Guid.NewGuid():N}" };
        if (at >= 0)
            list[at] = kept;
        else
            list.Add(kept);
        // Not written, it is lost when the next change reads the file again: said now.
        return persist ? Write() : null;
    }

    /// <summary>Renames an expression, refused for an empty, too long or taken name (another's, case ignored). Why not, or null.</summary>
    public string? Rename(string id, string to, bool persist = true)
    {
        if (NamedFaceFiles.NameProblem(to) is { } why)
            return why;
        var list = Target(persist);
        var at = list.FindIndex(item => item.Id == id);
        if (at < 0)
            return NoFace;
        if (list.Any(item => item.Id != id && Same(item.Name, to)))
            return Taken;
        list[at] = list[at] with { Name = to.Trim() };
        if (persist)
            Write();
        return null;
    }

    /// <summary>Deletes an expression. Why not, or null.</summary>
    public string? Delete(string id, bool persist = true)
    {
        if (Target(persist).RemoveAll(item => item.Id == id) == 0)
            return NoFace;
        if (persist)
            Write();
        return null;
    }

    /// <summary>Back to the saved expressions, dropping the changes made without saving.</summary>
    public void DropUnsaved() => unsaved = null;

    private static bool Same(string a, string b) => string.Equals(a.Trim(), b.Trim(), StringComparison.OrdinalIgnoreCase);

    /// <summary>The list a change goes to: the saved one with <paramref name="persist"/> (the unsaved copy dropped), else the unsaved copy.</summary>
    private List<NamedFace> Target(bool persist)
    {
        if (!persist)
            return unsaved ??= [.. saved];
        unsaved = null;
        // Another game client saved some since: this change goes on top of them.
        shared?.Reread(Reload);
        return saved;
    }

    /// <summary>A file that didn't read whole: backed up now, or else nothing is written over it until a backup succeeds.</summary>
    private void Unread(string why)
    {
        backupOwed = true;
        if (Backup() is not { } copy)
            Problem = $"{why}, and the file couldn't be backed up, so changes won't be saved this session.";
        else
            Problem = copy == path ? $"{why}; the file has since been deleted." : $"{why}; the file was backed up as {Path.GetFileName(copy)}.";
        warn?.Invoke(Problem);
    }

    /// <summary>Writes the saved expressions, unless a file that didn't read whole still can't be backed up. Why it failed when another try may do, or null.</summary>
    private string? Write()
    {
        if (path == null)
            return null;
        if (shared!.Blocked)
        {
            Problem = "The expressions weren't saved: another program is using their file. Try again.";
            warn?.Invoke(Problem);
            return Problem;
        }
        if (backupOwed && Backup() == null)
        {
            Problem = "The saved expressions file couldn't be read or backed up, so changes won't be saved this session.";
            warn?.Invoke(Problem);
            return null;
        }
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            PoseFiles.Save(path, JsonSerializer.SerializeToUtf8Bytes(NamedFaceFiles.Write(saved)));
            Problem = shared!.Written();
            return null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Problem = $"The expressions couldn't be saved: {e.Message}";
            warn?.Invoke(Problem);
            return Problem;
        }
    }

    /// <summary>
    /// Copies a file that didn't read whole to the first free backup name, never over an older backup; one holding the same bytes already is used
    /// as it is. The copy's path, or null when it failed. A file gone since needs none: its own path.
    /// </summary>
    private string? Backup()
    {
        try
        {
            if (!File.Exists(path))
            {
                backupOwed = false;
                return path;
            }
            var bytes = File.ReadAllBytes(path);
            for (var number = 0; ; number++)
            {
                var copy = number == 0 ? path + ".bak" : $"{path}.{number}.bak";
                if (File.Exists(copy) && !File.ReadAllBytes(copy).AsSpan().SequenceEqual(bytes))
                    continue;
                if (!File.Exists(copy))
                    File.Copy(path, copy, false);
                backupOwed = false;
                return copy;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            warn?.Invoke($"The saved expressions couldn't be backed up: {e.Message}");
            return null;
        }
    }
}
