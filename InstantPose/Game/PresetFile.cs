using System.Text.Json;
using InstantPose.Posing;

namespace InstantPose.Game;

/// <summary>
/// The file half of a preset store: the presets in their own file in the plugin's config folder, written whole and atomically on every saved
/// change (<see cref="PoseFiles.Save"/>), never in <c>Configuration</c>; a saved change goes on top of what another game client saved meanwhile
/// (<see cref="SharedFile"/>). A change made without <c>persist</c> (the Bridge tool's) goes to a copy that holds until <see cref="DropUnsaved"/>
/// or the next saved change, so a test never writes the file. A file that didn't read whole is copied to the first free of <c>.bak</c>,
/// <c>.1.bak</c>... before anything is written over it, and nothing is written until a copy succeeds (<see cref="Problem"/>). The store itself
/// says what the file holds and which names and ids it takes. Without a folder the presets are kept in memory only. Framework thread only. No
/// game access: the offline tests compile this file.
/// </summary>
internal abstract class PresetFile<T>
{
    protected static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };

    private readonly string called;
    private readonly SharedFile? shared;
    private readonly Action<string>? warn;
    private List<T>? unsaved;
    // The file didn't read whole and isn't backed up yet: nothing is written over it until it is.
    private bool backupOwed;

    /// <param name="folder">The plugin's config folder; null keeps the presets in memory only.</param>
    /// <param name="fileName">The file's name in it.</param>
    /// <param name="called">What the messages call the presets.</param>
    /// <param name="warn">Gets a file that couldn't be read whole (kept as a backup) or written.</param>
    protected PresetFile(string? folder, string fileName, string called, Action<string>? warn)
    {
        this.called = called;
        this.warn = warn;
        if (folder == null)
            return;
        FilePath = Path.Combine(folder, fileName);
        shared = new SharedFile(FilePath);
        Load();
    }

    /// <summary>
    /// For the panel: the file that didn't read whole and where its copy is, until the next save writes it; or why the presets aren't being
    /// saved to the file. Null when all is well.
    /// </summary>
    public string? Problem { get; private set; }

    /// <summary>Whether the presets shown are the Bridge tool's unsaved copy.</summary>
    public bool Unsaved => unsaved != null;

    /// <summary>Back to the saved presets, dropping the changes made without saving.</summary>
    public void DropUnsaved() => unsaved = null;

    /// <summary>The file, or null without a folder.</summary>
    protected string? FilePath { get; }

    /// <summary>The saved presets, whatever a test's unsaved copy holds.</summary>
    protected List<T> Saved { get; private set; } = [];

    /// <summary>The presets in the order first saved: the saved ones, or the Bridge tool's changes to them until <see cref="DropUnsaved"/>.</summary>
    protected IReadOnlyList<T> Shown => unsaved ?? Saved;

    /// <summary>The presets a file's bytes hold and how many were skipped; throws when it isn't such a file. Called while the store is being made.</summary>
    protected abstract (List<T> Read, int Skipped) Parse(byte[] file);

    /// <summary>The file's bytes for <paramref name="presets"/>.</summary>
    protected abstract byte[] Bytes(List<T> presets);

    /// <summary>What the messages about reading the file call the presets.</summary>
    protected virtual string CalledInFile => called;

    protected virtual string BackedUpAs => "it was backed up as";

    protected virtual string NotSaved(string why) => $"The {called} couldn't be saved: {why}";

    /// <summary>The list a change goes to: the saved one with <paramref name="persist"/> (the unsaved copy dropped), else the unsaved copy.</summary>
    protected List<T> Target(bool persist)
    {
        if (!persist)
            return unsaved ??= [.. Saved];
        unsaved = null;
        Reread();
        return Saved;
    }

    /// <summary>Reads the file again when another game client saved some since, so a change goes on top of them.</summary>
    protected void Reread() => shared?.Reread(Load);

    /// <summary>Writes the saved presets, unless a file that didn't read whole still can't be backed up. Why it failed when another try may do, or null.</summary>
    protected string? Write()
    {
        if (FilePath == null)
            return null;
        if (shared!.Blocked)
            return Say($"The {called} weren't saved: another program is using their file. Try again.");
        if (backupOwed && Backup() == null)
        {
            Say($"The {CalledInFile} file couldn't be read or backed up, so changes won't be saved this session.");
            return null;
        }
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            PoseFiles.Save(FilePath, Bytes(Saved));
            Problem = shared.Written();
            return null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return Say(NotSaved(e.Message));
        }
    }

    /// <summary>Reads the saved presets from the file; one that can't be read leaves them as they were. What there is to say about it, or null.</summary>
    private string? Load()
    {
        Problem = null;
        var before = Saved;
        Saved = [];
        try
        {
            shared!.Seen();
            if (!File.Exists(FilePath))
                return null;
            (Saved, var skipped) = Parse(File.ReadAllBytes(FilePath));
            if (skipped > 0)
                Unread($"Some {CalledInFile} couldn't be read and were skipped ({skipped})");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidDataException or NotSupportedException or
                                      InvalidOperationException or ArgumentException)
        {
            Saved = before;
            Unread($"The {CalledInFile} couldn't be read ({e.Message})");
        }
        return Problem;
    }

    /// <summary>A file that didn't read whole: backed up now, or else nothing is written over it until a backup succeeds.</summary>
    private void Unread(string why)
    {
        backupOwed = true;
        if (Backup() is not { } copy)
            Say($"{why}, and the file couldn't be backed up, so changes won't be saved this session.");
        else
            Say(copy == FilePath ? $"{why}; the file has since been deleted." : $"{why}; {BackedUpAs} {Path.GetFileName(copy)}.");
    }

    private string Say(string problem)
    {
        Problem = problem;
        warn?.Invoke(problem);
        return problem;
    }

    /// <summary>
    /// Copies a file that didn't read whole to the first free name of <c>.bak</c>, <c>.1.bak</c>, <c>.2.bak</c>..., never over an older backup, so
    /// the next save, which writes only what was read, loses nothing; a backup holding the same bytes already (the same file read again at the
    /// next load) is used as it is. The copy's path, or null when it failed. A file gone since needs none: its own path.
    /// </summary>
    private string? Backup()
    {
        try
        {
            if (!File.Exists(FilePath))
            {
                backupOwed = false;
                return FilePath;
            }
            var bytes = File.ReadAllBytes(FilePath);
            for (var number = 0; ; number++)
            {
                var copy = number == 0 ? FilePath + ".bak" : $"{FilePath}.{number}.bak";
                if (File.Exists(copy) && !File.ReadAllBytes(copy).AsSpan().SequenceEqual(bytes))
                    continue;
                if (!File.Exists(copy))
                    File.Copy(FilePath, copy, false);
                backupOwed = false;
                return copy;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            warn?.Invoke($"The saved {called} couldn't be backed up: {e.Message}");
            return null;
        }
    }
}
