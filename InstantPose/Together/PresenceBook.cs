using System.Security.Cryptography;
using System.Text.Json;
using InstantPose.Posing;

namespace InstantPose.Together;

/// <summary>How the key a contact goes by in the directory stands with you.</summary>
internal enum PeerTrust
{
    /// <summary>The key you confirmed as theirs.</summary>
    Confirmed,

    /// <summary>You never confirmed one as theirs.</summary>
    New,

    /// <summary>Another key than the one you confirmed: someone else under their name, or they lost theirs (a new computer).</summary>
    Changed,
}

/// <summary>
/// The keys the party and friends directory goes by (gpose-together-map section 3.15), all under tags (<see cref="PresenceTags"/>), never names
/// or content ids: one of your own per character, kept between runs so your contacts' clients know you again (and never one for two characters,
/// which would tell contacts they are the same player's), and per contact the key you confirmed as theirs. A tag alone proves nothing: anyone who
/// knows a content id can work it out. A message that opens with the pair's key does: only the two private keys make it. A file of its own in the
/// plugin's config folder, never in <c>Configuration</c>, which people share when they ask for help; written atomically, and read again before
/// each write, as a second game shares the folder. Without a folder it is kept in memory only. Framework thread only. No game access: the
/// offline tests compile this file.
/// </summary>
internal sealed class PresenceBook
{
    public const string FileName = "TogetherKeys.json";

    private sealed record SavedFile(int Version, Dictionary<string, string>? Own, Dictionary<string, string>? Confirmed);

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    private readonly string? path;
    private readonly Action<string>? warn;
    // Your private keys and your contacts' public ones, by tag.
    private readonly Dictionary<string, string> own = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> confirmed = new(StringComparer.Ordinal);
    // The tags confirmed here that the file doesn't hold yet (it couldn't be written): what it says of them is older.
    private readonly HashSet<string> owed = new(StringComparer.Ordinal);

    /// <param name="folder">The plugin's config folder; null keeps them in memory only.</param>
    /// <param name="warn">Gets a file that couldn't be read (kept as .bak when it is damaged) or written.</param>
    public PresenceBook(string? folder, Action<string>? warn = null)
    {
        this.warn = warn;
        path = folder != null ? Path.Combine(folder, FileName) : null;
        Read();
    }

    /// <summary>Your key pair as the character with the tag, made the first time; one that can't be saved is for this run only.</summary>
    public PresenceKeys Keys(string tag)
    {
        var readable = Read();
        if (own.TryGetValue(tag, out var saved) && PresenceKeys.Load(saved) is { } kept)
            return kept;
        var made = new PresenceKeys();
        if (made.Save() is { } text)
        {
            own[tag] = text;
            if (readable)
                Write();
        }
        else
            warn?.Invoke("GPose Together's key can't be kept on this system: party members and friends are asked about you again after each start.");
        return made;
    }

    public PeerTrust Trust(string tag, string key) => !confirmed.TryGetValue(tag, out var known) ? PeerTrust.New : known == key ? PeerTrust.Confirmed : PeerTrust.Changed;

    /// <summary>The key confirmed as the contact's, in place of one before.</summary>
    public void Confirm(string tag, string key)
    {
        if (Trust(tag, key) == PeerTrust.Confirmed)
            return;
        var readable = Read();
        confirmed[tag] = key;
        owed.Add(tag);
        if (readable)
            Write();
    }

    /// <summary>What the file holds taken over what is kept here; false when it is there but can't be opened now, so it must not be written over.</summary>
    private bool Read()
    {
        if (path == null || !File.Exists(path))
            return true;
        try
        {
            var saved = JsonSerializer.Deserialize<SavedFile>(File.ReadAllText(path));
            // A null can only come from a file edited by hand.
            foreach (var (tag, key) in saved?.Own ?? [])
                if (key != null)
                    own[tag] = key;
            foreach (var (tag, key) in saved?.Confirmed ?? [])
                if (key != null && !owed.Contains(tag))
                    confirmed[tag] = key;
            return true;
        }
        catch (JsonException e)
        {
            warn?.Invoke($"GPose Together's keys couldn't be read ({e.Message}); the file is kept as {FileName}.bak.");
            try { File.Copy(path, path + ".bak", true); }
            catch (Exception copy) when (copy is IOException or UnauthorizedAccessException) { return false; }
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            warn?.Invoke($"GPose Together's keys couldn't be read: {e.Message}");
            return false;
        }
    }

    private void Write()
    {
        if (path == null)
            return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            PoseFiles.Save(path, JsonSerializer.SerializeToUtf8Bytes(new SavedFile(1, own, confirmed), JsonOptions));
            owed.Clear();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            warn?.Invoke($"GPose Together's keys couldn't be saved: {e.Message}");
        }
    }
}
