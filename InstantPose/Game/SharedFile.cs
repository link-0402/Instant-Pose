namespace InstantPose.Game;

/// <summary>
/// A file of the plugin's config folder that another game client may write too, each keeping the whole of it in memory: whether it changed since
/// this client last read or wrote it, so a change is made to what is there now and never puts back an older whole. No game access: the offline
/// tests compile this file.
/// </summary>
internal sealed class SharedFile(string path)
{
    private (DateTime Written, long Length)? seen;

    /// <summary>Whether the file is there and isn't as this client last saw it.</summary>
    public bool Changed => Stamp() is { } now && now != seen;

    /// <summary>Whether the last <see cref="Reread"/> couldn't open the file: writing now would put this client's older whole over it.</summary>
    public bool Blocked { get; private set; }

    /// <summary>What a re-read had to say (a preset skipped, a backup made), for after the write that follows it.</summary>
    public string? Note { get; private set; }

    /// <summary>The file as it is now is known: call before reading it, and after writing it.</summary>
    public void Seen() => seen = Stamp();

    /// <summary>Reads the file again with <paramref name="load"/>, which gives what there is to say about it, when it <see cref="Changed"/>.</summary>
    public void Reread(Func<string?> load)
    {
        Blocked = false;
        if (!Changed)
            return;
        try
        {
            // Opened first: a file another client is writing right now is no broken one.
            using (File.OpenRead(path))
            {
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Blocked = true;
            return;
        }
        Note = load();
    }

    /// <summary>The file was written: known as it is now. What the re-read before had to say, once.</summary>
    public string? Written()
    {
        Seen();
        var note = Note;
        Note = null;
        return note;
    }

    private (DateTime Written, long Length)? Stamp()
    {
        var file = new FileInfo(path);
        return file.Exists ? (file.LastWriteTimeUtc, file.Length) : null;
    }
}