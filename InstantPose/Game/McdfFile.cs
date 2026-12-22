using System.Buffers.Binary;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using K4os.Compression.LZ4.Legacy;

namespace InstantPose.Game;

/// <summary>One file an MCDF carries: the game paths it stands for (checked, lower case), its byte count and its hash (checked hex, never a path).</summary>
internal sealed record McdfEntry(IReadOnlyList<string> GamePaths, long Length, string Hash);

/// <summary>A swap an MCDF carries: the game paths (checked, lower case) and the game path they are redirected to (checked the same way).</summary>
internal sealed record McdfSwap(IReadOnlyList<string> GamePaths, string Target);

/// <summary>
/// An MCDF's header as read: its description, Glamourer state (base64, Glamourer's own), Customize+ profile (decoded from the file's base64 to
/// Customize+'s JSON; null for none), Penumbra meta string, files and swaps.
/// </summary>
internal sealed record McdfHeader(string Description, string Glamourer, string? CustomizePlus, string Manipulations, IReadOnlyList<McdfEntry> Files,
    IReadOnlyList<McdfSwap> Swaps)
{
    /// <summary>The bytes the files take after the header.</summary>
    public long Bytes => Files.Sum(file => file.Length);

    /// <summary>The game paths the files and swaps redirect.</summary>
    public int Paths => Files.Sum(file => file.GamePaths.Count) + Swaps.Sum(swap => swap.GamePaths.Count);
}

/// <summary>
/// An MCDF read and extracted: the file's name, its header, the folder its files went into (under <see cref="McdfFolders"/>), Penumbra's
/// redirects, each game path to an extracted file or, for a swap, to another game path, and the file's full path (null when not read from disk).
/// </summary>
internal sealed record McdfLoad(string Source, McdfHeader Header, string Folder, IReadOnlyDictionary<string, string> Redirects, string? FullPath = null);

/// <summary>
/// Mare's character data file (MCDF, by rootdarkarchon, MIT; see THIRD-PARTY-NOTICES.md), as Brio's <c>Services/MCDF/API/Data/MareCharaFileHeader.cs</c>
/// and <c>MCDFService.cs</c> and Ktisis's <c>Data/Mcdf/McdfReader.cs</c> read it (p7-map section 4): one LZ4 legacy stream; inside, "MCDF",
/// version 1, an int32 length and that many bytes of UTF-8 JSON (<c>Description</c>, <c>GlamourerData</c>, <c>CustomizePlusData</c>,
/// <c>ManipulationData</c>, <c>Files[]</c> with <c>GamePaths</c>, <c>Length</c>, <c>Hash</c>, and <c>FileSwaps[]</c> with <c>GamePaths</c>,
/// <c>FileSwapPath</c>), then each file's bytes in <c>Files</c> order. Unlike both, nothing in the file is trusted (p7-map decision 3): every
/// length is capped and read in chunks against what the stream still holds, a hash must be 40 (SHA-1, Mare's) or 64 (BLAKE3, Brio's) hex digits
/// and never names a file, every game path and swap target must be a relative game path (<see cref="GamePathProblem"/>), and the files are
/// written under the import's own folder by their position. A file that breaks any rule is refused whole, with the reason. No game access:
/// the offline tests compile this file. Any thread.
/// </summary>
internal static class McdfFiles
{
    public const string Extension = ".mcdf";

    /// <summary>"MCDF" read as a little-endian int32.</summary>
    public const uint Magic = 0x4644434D;

    public const byte Version = 1;
    public const int MaxHeaderBytes = 16 * 1024 * 1024;
    public const int MaxFiles = 20_000;
    public const int MaxSwaps = 20_000;
    public const int MaxPathsPerEntry = 1_000;
    public const int MaxPathLength = 260;
    public const long MaxFileBytes = 1L << 30;
    public const long MaxTotalBytes = 8L << 30;

    /// <summary>The compressed file's own size, past which it isn't opened.</summary>
    public const long MaxSourceBytes = 8L << 30;

    private static readonly char[] Refused = ['*', '?', '"', '<', '>', '|'];
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    /// <summary>The MCDF's decompressed stream over the file's (Brio's and Ktisis's flags).</summary>
    public static Stream Decompress(Stream compressed) => new LZ4Stream(compressed, LZ4StreamMode.Decompress, LZ4StreamFlags.HighCompression);

    /// <summary>
    /// The header from the decompressed stream, left at the first file's bytes; null with why. The header length is capped before anything is
    /// allocated for it, and the JSON is read field by field: a field of the wrong type is refused, a missing or null one is empty.
    /// </summary>
    public static McdfHeader? ReadHeader(Stream data, out string? problem)
    {
        Span<byte> head = stackalloc byte[9];
        var got = data.ReadAtLeast(head, head.Length, false);
        if (got < 4 || BinaryPrimitives.ReadUInt32LittleEndian(head) != Magic)
        {
            problem = "It isn't an MCDF file.";
            return null;
        }
        if (got < 5 || head[4] != Version)
        {
            problem = got < 5 ? "The file ends before its version." : $"Its MCDF version is {head[4]}; only version {Version} is supported.";
            return null;
        }
        if (got < head.Length)
        {
            problem = "The file ends before its header length.";
            return null;
        }
        var length = BinaryPrimitives.ReadInt32LittleEndian(head[5..]);
        if (length <= 0)
        {
            problem = $"Its header length {length} isn't valid.";
            return null;
        }
        if (length > MaxHeaderBytes)
        {
            problem = $"Its header is larger than {MaxHeaderBytes / (1024 * 1024)} MB.";
            return null;
        }
        var json = new byte[length];
        got = data.ReadAtLeast(json, length, false);
        if (got < length)
        {
            problem = $"The file ends inside its header ({got} of {length} bytes).";
            return null;
        }
        return Parse(json, out problem);
    }

    private static McdfHeader? Parse(byte[] json, out string? problem)
    {
        try
        {
            using var document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 16 });
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                problem = "Its header isn't a JSON object.";
                return null;
            }
            if (Text(root, "Description", out problem) is not { } description || Text(root, "GlamourerData", out problem) is not { } glamourer ||
                Text(root, "CustomizePlusData", out problem) is not { } customize || Text(root, "ManipulationData", out problem) is not { } manipulations)
                return null;
            string? profile = null;
            if (customize.Length > 0)
            {
                var bytes = new byte[customize.Length];
                if (!Convert.TryFromBase64String(customize, bytes, out var written))
                {
                    problem = "Its Customize+ data isn't base64.";
                    return null;
                }
                try
                {
                    profile = StrictUtf8.GetString(bytes, 0, written);
                }
                catch (DecoderFallbackException)
                {
                    problem = "Its Customize+ data isn't UTF-8 text.";
                    return null;
                }
            }
            if (Files(root, out problem) is not { } files || Swaps(root, out problem) is not { } swaps)
                return null;
            problem = null;
            return new McdfHeader(description, glamourer, profile is { Length: > 0 } ? profile : null, manipulations, files, swaps);
        }
        catch (JsonException e)
        {
            problem = $"Its header isn't valid JSON: {e.Message}";
            return null;
        }
    }

    private static List<McdfEntry>? Files(JsonElement root, out string? problem)
    {
        if (Items(root, "Files", MaxFiles, "files", out problem) is not { } items)
            return null;
        var files = new List<McdfEntry>(items.Count);
        long total = 0;
        for (var i = 0; i < items.Count; i++)
        {
            var where = $"File {i + 1}";
            if (items[i].ValueKind != JsonValueKind.Object)
            {
                problem = $"{where} isn't a JSON object.";
                return null;
            }
            if (PathList(items[i], where, out problem) is not { } paths)
                return null;
            if (!items[i].TryGetProperty("Length", out var lengthValue) || lengthValue.ValueKind != JsonValueKind.Number || !lengthValue.TryGetInt64(out var length))
            {
                problem = $"{where} has no whole-number Length.";
                return null;
            }
            if (length < 0)
            {
                problem = $"{where}'s length {length} is negative.";
                return null;
            }
            if (length > MaxFileBytes)
            {
                problem = $"{where} is larger than {MaxFileBytes >> 30} GB.";
                return null;
            }
            total += length;
            if (total > MaxTotalBytes)
            {
                problem = $"Its files add up to more than {MaxTotalBytes >> 30} GB.";
                return null;
            }
            if (Text(items[i], "Hash", out problem) is not { } hash)
                return null;
            if (!IsHash(hash))
            {
                problem = $"{where}'s hash isn't 40 or 64 hex digits.";
                return null;
            }
            files.Add(new McdfEntry(paths, length, hash.ToUpperInvariant()));
        }
        problem = null;
        return files;
    }

    private static List<McdfSwap>? Swaps(JsonElement root, out string? problem)
    {
        if (Items(root, "FileSwaps", MaxSwaps, "swaps", out problem) is not { } items)
            return null;
        var swaps = new List<McdfSwap>(items.Count);
        for (var i = 0; i < items.Count; i++)
        {
            var where = $"Swap {i + 1}";
            if (items[i].ValueKind != JsonValueKind.Object)
            {
                problem = $"{where} isn't a JSON object.";
                return null;
            }
            if (PathList(items[i], where, out problem) is not { } paths || Text(items[i], "FileSwapPath", out problem) is not { } raw)
                return null;
            if (GamePathProblem(raw, out var target) is { } why)
            {
                problem = $"{where}'s target \"{Shown(raw)}\" {why}.";
                return null;
            }
            swaps.Add(new McdfSwap(paths, target));
        }
        problem = null;
        return swaps;
    }

    private static List<string>? PathList(JsonElement item, string where, out string? problem)
    {
        if (Items(item, "GamePaths", MaxPathsPerEntry, $"game paths in {where.ToLowerInvariant()}", out problem) is not { } items)
            return null;
        var paths = new List<string>(items.Count);
        foreach (var value in items)
        {
            if (value.ValueKind != JsonValueKind.String)
            {
                problem = $"{where} has a game path that isn't text.";
                return null;
            }
            var raw = value.GetString();
            if (GamePathProblem(raw, out var path) is { } why)
            {
                problem = $"{where}'s game path \"{Shown(raw)}\" {why}.";
                return null;
            }
            paths.Add(path);
        }
        return paths;
    }

    /// <summary>The array under the name (missing or null: empty), at most <paramref name="cap"/> long; null with why.</summary>
    private static List<JsonElement>? Items(JsonElement owner, string name, int cap, string what, out string? problem)
    {
        problem = null;
        if (!owner.TryGetProperty(name, out var value) || value.ValueKind == JsonValueKind.Null)
            return [];
        if (value.ValueKind != JsonValueKind.Array)
        {
            problem = $"Its {name} isn't a JSON array.";
            return null;
        }
        if (value.GetArrayLength() > cap)
        {
            problem = $"It has {value.GetArrayLength()} {what}; the limit is {cap}.";
            return null;
        }
        return [.. value.EnumerateArray()];
    }

    /// <summary>The text under the name (missing or null: empty); null with why when it is another type.</summary>
    private static string? Text(JsonElement owner, string name, out string? problem)
    {
        problem = null;
        if (!owner.TryGetProperty(name, out var value) || value.ValueKind == JsonValueKind.Null)
            return string.Empty;
        if (value.ValueKind == JsonValueKind.String)
            return value.GetString() ?? string.Empty;
        problem = $"Its {name} isn't text.";
        return null;
    }

    /// <summary>A file hash as Mare (SHA-1) or Brio (BLAKE3) writes it: exactly 40 or 64 hex digits.</summary>
    public static bool IsHash(string? hash) => hash is { Length: 40 or 64 } && hash.All(char.IsAsciiHexDigit);

    /// <summary>
    /// Why the text isn't a game path Penumbra may be given, or null with it in lower case: printable ASCII only, at most
    /// <see cref="MaxPathLength"/> characters, forward slashes, relative (no leading slash, no drive), no empty, "." or ".." folder, and none of
    /// the characters Windows refuses in a path. A swap target passes the same rule, so it can only name a file in the game's data.
    /// </summary>
    public static string? GamePathProblem(string? raw, out string path)
    {
        path = string.Empty;
        if (string.IsNullOrEmpty(raw))
            return "is empty";
        if (raw.Length > MaxPathLength)
            return $"is longer than {MaxPathLength} characters";
        foreach (var c in raw)
            if (c < 0x20 || c > 0x7E)
                return "has a character outside printable ASCII";
        if (raw.Contains('\\'))
            return "uses a backslash";
        if (raw.Contains(':'))
            return "names a drive";
        if (raw.IndexOfAny(Refused) >= 0)
            return "has a character Windows refuses in a path";
        if (raw[0] == '/')
            return "is rooted";
        foreach (var segment in raw.Split('/'))
        {
            if (segment.Length == 0)
                return "has an empty folder name";
            if (segment == "..")
                return "climbs out of its folder";
            if (segment == ".")
                return "has a '.' folder";
        }
        path = raw.ToLowerInvariant();
        return null;
    }

    /// <summary>
    /// Walks the files' bytes after the header without keeping them: why the stream ends early, or null; <paramref name="trailing"/> when bytes
    /// follow the last file.
    /// </summary>
    public static string? Verify(Stream data, McdfHeader header, out bool trailing)
    {
        trailing = false;
        var buffer = new byte[81920];
        for (var i = 0; i < header.Files.Count; i++)
        {
            var copied = Copy(data, null, header.Files[i].Length, buffer, CancellationToken.None);
            if (copied < header.Files[i].Length)
                return Truncated(i, copied, header.Files[i].Length);
        }
        trailing = data.Read(buffer, 0, 1) > 0;
        return null;
    }

    /// <summary>
    /// Writes each file with a game path into <paramref name="folder"/> by its position (<see cref="FileIn"/>), each exactly as long as the header
    /// says, created or truncated; a file with no game path is read past. The redirects: each game path to its file, then each swap's paths to
    /// its target, a later one replacing an earlier (Brio's and Ktisis's order). Why the stream ended early, or null.
    /// </summary>
    public static string? Extract(Stream data, McdfHeader header, string folder, CancellationToken token, out IReadOnlyDictionary<string, string> redirects)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        redirects = map;
        var buffer = new byte[81920];
        for (var i = 0; i < header.Files.Count; i++)
        {
            token.ThrowIfCancellationRequested();
            var entry = header.Files[i];
            long copied;
            if (entry.GamePaths.Count == 0)
                copied = Copy(data, null, entry.Length, buffer, token);
            else
            {
                var target = FileIn(folder, i) ?? throw new InvalidOperationException($"File {i + 1}'s path left the import folder.");
                using (var output = new FileStream(target, FileMode.Create, FileAccess.Write, FileShare.None))
                    copied = Copy(data, output, entry.Length, buffer, token);
                foreach (var path in entry.GamePaths)
                    map[path] = target;
            }
            if (copied < entry.Length)
                return Truncated(i, copied, entry.Length);
        }
        foreach (var swap in header.Swaps)
            foreach (var path in swap.GamePaths)
                map[path] = swap.Target;
        return null;
    }

    /// <summary>The file the entry at <paramref name="index"/> is written to: its position, never anything from the file, checked to lie inside the folder; null when it doesn't.</summary>
    public static string? FileIn(string folder, int index)
    {
        if (index < 0)
            return null;
        var path = Path.GetFullPath(Path.Combine(folder, $"{index:D5}.tmp"));
        return McdfFolders.Inside(folder, path) ? path : null;
    }

    /// <summary>The MCDF at the path read whole without writing anything: its header, or null with why; <paramref name="trailing"/> as <see cref="Verify"/>.</summary>
    public static McdfHeader? Inspect(string path, out string? problem, out bool trailing)
    {
        trailing = false;
        try
        {
            if (new FileInfo(path).Length > MaxSourceBytes)
            {
                problem = $"The MCDF file is larger than {MaxSourceBytes >> 30} GB.";
                return null;
            }
            using var file = File.OpenRead(path);
            using var data = Decompress(file);
            if (ReadHeader(data, out problem) is not { } header)
                return null;
            problem = Verify(data, header, out trailing);
            return problem == null ? header : null;
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            problem = $"Couldn't read the MCDF file: {e.Message}";
            return null;
        }
    }

    /// <summary>
    /// The MCDF at the path read and its files extracted into a new folder of <paramref name="folders"/>: the load, or null with why (the folder
    /// dropped again). Off the framework thread.
    /// </summary>
    public static McdfLoad? Load(string path, McdfFolders folders, CancellationToken token, out string? problem)
    {
        string? folder = null;
        try
        {
            if (new FileInfo(path).Length > MaxSourceBytes)
            {
                problem = $"The MCDF file is larger than {MaxSourceBytes >> 30} GB.";
                return null;
            }
            using var file = File.OpenRead(path);
            using var data = Decompress(file);
            if (ReadHeader(data, out problem) is not { } header)
                return null;
            folder = folders.Create();
            problem = Extract(data, header, folder, token, out var redirects);
            if (problem == null)
                return new McdfLoad(Path.GetFileName(path), header, folder, redirects, Path.GetFullPath(path));
        }
        catch (OperationCanceledException)
        {
            problem = "Reading the MCDF file was cancelled.";
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            problem = $"Couldn't read the MCDF file: {e.Message}";
        }
        if (folder != null)
            folders.Drop(folder);
        return null;
    }

    /// <summary>Up to <paramref name="length"/> bytes from the stream into <paramref name="output"/> (null: dropped), in chunks: how many there were.</summary>
    private static long Copy(Stream data, Stream? output, long length, byte[] buffer, CancellationToken token)
    {
        long copied = 0;
        while (copied < length)
        {
            token.ThrowIfCancellationRequested();
            var read = data.Read(buffer, 0, (int)Math.Min(buffer.Length, length - copied));
            if (read <= 0)
                break;
            output?.Write(buffer, 0, read);
            copied += read;
        }
        return copied;
    }

    private static string Truncated(int index, long copied, long length) => $"The file ends inside file {index + 1} ({copied} of {length} bytes).";

    /// <summary>A path from the file as a message shows it: at most 80 characters, control characters as '?'.</summary>
    private static string Shown(string? raw)
    {
        if (raw == null)
            return string.Empty;
        var text = new string([.. raw.Take(80).Select(c => char.IsControl(c) ? '?' : c)]);
        return raw.Length > 80 ? text + "..." : text;
    }
}

/// <summary>
/// The folder MCDF files are extracted into (p7-map section 4): <see cref="LeafName"/>, one for each game process
/// (<see cref="McdfProcessFolders"/>), with one folder per import named by a new GUID. Only that folder and those directly in it are ever deleted: the whole at load and unload, one import with its spawn. No game
/// access: the offline tests compile this file. Any thread.
/// </summary>
internal sealed class McdfFolders
{
    public const string LeafName = "mcdf-temp";

    public McdfFolders(string root)
    {
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        if (!string.Equals(Path.GetFileName(full), LeafName, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException($"The MCDF folder must be named {LeafName}.", nameof(root));
        Root = full;
    }

    public string Root { get; }

    /// <summary>The import folders there now.</summary>
    public int Count => Directory.Exists(Root) ? Directory.GetDirectories(Root).Length : 0;

    /// <summary>A new, empty import folder.</summary>
    public string Create()
    {
        var folder = Path.Combine(Root, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        return folder;
    }

    /// <summary>Whether <paramref name="path"/> lies inside <paramref name="folder"/> (not the folder itself), both made full.</summary>
    public static bool Inside(string folder, string path)
    {
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder)) + Path.DirectorySeparatorChar;
        return Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)).StartsWith(root, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Whether the folder is an import folder of this root: directly inside it.</summary>
    public bool Owns(string folder)
    {
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        return string.Equals(Path.GetDirectoryName(full), Root, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Deletes one import folder of this root with its files; any other folder is left alone. Why not, or null.</summary>
    public string? Drop(string folder)
    {
        if (!Owns(folder))
            return $"{folder} isn't an MCDF import folder, so it was left alone.";
        try
        {
            if (Directory.Exists(folder))
                Directory.Delete(folder, true);
            return null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return e.Message;
        }
    }

    /// <summary>Deletes the whole folder (load and unload). Why not, or null.</summary>
    public string? Clear()
    {
        try
        {
            if (Directory.Exists(Root))
                Directory.Delete(Root, true);
            return null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return e.Message;
        }
    }
}

/// <summary>
/// Each game process's own MCDF folder, <c>&lt;process id&gt;-&lt;start time&gt;\mcdf-temp</c> in one parent folder: a client that loads or closes never
/// deletes the files a spawn in another running client still uses. A start time is a UTC file time. No game access: the offline tests compile this
/// file. Any thread.
/// </summary>
internal static class McdfProcessFolders
{
    public static McdfFolders For(string parent, int pid, long started) => new(Path.Combine(parent, $"{pid}-{started}", McdfFolders.LeafName));

    /// <summary>Deletes a process's MCDF folder, then the folder above it while nothing else is in there. Why not, or null.</summary>
    public static string? Clear(McdfFolders folders)
    {
        if (folders.Clear() is { } problem)
            return problem;
        try
        {
            var above = Path.GetDirectoryName(folders.Root)!;
            if (Directory.Exists(above))
                Directory.Delete(above);
            return null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return e.Message;
        }
    }

    /// <summary>
    /// Deletes what earlier runs left in <paramref name="parent"/>: <paramref name="own"/> (this process's, after a hot reload whose unload failed),
    /// the folders of processes <paramref name="running"/> says are gone, and the folder every client shared in earlier versions, while this is the
    /// only client (<paramref name="alone"/>). A folder named otherwise is left alone. Why not, for each that couldn't be deleted.
    /// </summary>
    public static List<string> ClearLeft(string parent, McdfFolders own, Func<int, long, bool> running, Func<bool> alone)
    {
        var problems = new List<string>();
        void Note(string? problem)
        {
            if (problem != null)
                problems.Add(problem);
        }
        Note(Clear(own));
        var shared = new McdfFolders(Path.Combine(parent, McdfFolders.LeafName));
        if (Directory.Exists(shared.Root) && alone())
            Note(shared.Clear());
        try
        {
            foreach (var folder in Directory.Exists(parent) ? Directory.GetDirectories(parent) : [])
                if (Path.GetFileName(folder).Split('-') is [var id, var time] &&
                    int.TryParse(id, NumberStyles.None, CultureInfo.InvariantCulture, out var pid) &&
                    long.TryParse(time, NumberStyles.None, CultureInfo.InvariantCulture, out var started) && !running(pid, started))
                    Note(Clear(new McdfFolders(Path.Combine(folder, McdfFolders.LeafName))));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            problems.Add(e.Message);
        }
        return problems;
    }

    /// <summary>Whether the process still runs: its id is in use by one started at that time. One that can't be asked counts as running.</summary>
    public static bool Running(int pid, long started)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            return process.StartTime.ToFileTimeUtc() == started;
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException)
        {
            // No process has the id, or it ended just now.
            return false;
        }
        catch (Win32Exception)
        {
            return true;
        }
    }

    /// <summary>Whether no other process of <paramref name="self"/>'s name runs.</summary>
    public static bool Alone(Process self)
    {
        var named = Process.GetProcessesByName(self.ProcessName);
        var others = named.Any(process => process.Id != self.Id);
        foreach (var process in named)
            process.Dispose();
        return !others;
    }
}

/// <summary>An MCDF waiting for our spawn just made to settle: the spawn and the file read and extracted for it.</summary>
internal sealed class McdfPending(LookActor actor, McdfLoad load)
{
    public LookActor Actor { get; } = actor;

    public McdfLoad Load { get; } = load;

    public int Frames { get; set; }
}

/// <summary>The last MCDF apply: on which spawn, which file, whether it went on, and why not or what was left out.</summary>
internal sealed record McdfResult(LookActor Actor, string Source, bool Applied, string? Problem);

/// <summary>
/// The spawns from an MCDF (row 4): our spawn of your GPose character waits here with its file, read and extracted already, until it has
/// settled, then <paramref name="apply"/> puts the file on it. An entry whose spawn goes, changes or waits past <see cref="MaxWaitFrames"/> is
/// dropped with its folder. No game access: the offline tests compile this file. Framework thread only.
/// </summary>
/// <param name="spawnSettled">Whether the actor is our spawn and has settled; null when it is no longer our spawn.</param>
/// <param name="apply">Puts the file on our spawn at the index, which takes its folder whatever the outcome.</param>
internal sealed class McdfQueue(McdfFolders folders, Func<LookActor, bool?> spawnSettled, Func<int, McdfLoad, (bool Applied, string? Problem)> apply,
    Action<string>? warn = null)
{
    /// <summary>As <see cref="CharaApplies.MaxWaitFrames"/>: past a spawn's longest settle.</summary>
    public const int MaxWaitFrames = 1500;

    private readonly List<McdfPending> pending = [];

    public IReadOnlyList<McdfPending> Pending => pending;

    public McdfResult? Last { get; private set; }

    public bool Waiting(int objectIndex) => pending.Any(entry => entry.Actor.ObjectIndex == objectIndex);

    /// <summary>The file for our spawn just made, put on once it has settled; one waiting for the same index goes first.</summary>
    public void Queue(LookActor spawn, McdfLoad load)
    {
        foreach (var entry in pending.Where(entry => entry.Actor.ObjectIndex == spawn.ObjectIndex).ToList())
            Drop(entry, null);
        pending.Add(new McdfPending(spawn, load));
    }

    /// <summary>Keeps an apply's outcome for the Appearance window and the Bridge.</summary>
    public void Record(McdfResult result) => Last = result;

    /// <summary>Called every framework tick, after the spawns' step: each spawn settled gets its file.</summary>
    public void Step()
    {
        foreach (var entry in pending.ToList())
        {
            entry.Frames++;
            var settled = spawnSettled(entry.Actor);
            if (settled == null)
            {
                Drop(entry, "The actor was gone before its MCDF file was applied.");
                continue;
            }
            if (settled == false)
            {
                if (entry.Frames > MaxWaitFrames)
                    Drop(entry, $"The actor wasn't ready within {MaxWaitFrames} frames, so its MCDF file wasn't applied.");
                continue;
            }
            pending.Remove(entry);
            var (applied, problem) = apply(entry.Actor.ObjectIndex, entry.Load);
            Last = new McdfResult(entry.Actor, entry.Load.Source, applied, problem);
            if (problem != null)
                warn?.Invoke($"Spawn {entry.Actor.ObjectIndex}: {problem}");
        }
    }

    /// <summary>The tracker dropped the actor at the index: what waits for it goes, with its folder.</summary>
    public void ActorGone(int objectIndex)
    {
        foreach (var entry in pending.Where(entry => entry.Actor.ObjectIndex == objectIndex).ToList())
            Drop(entry, null);
    }

    /// <summary>Every waiting file forgotten with its folder (an exit); how many.</summary>
    public int Clear()
    {
        var count = pending.Count;
        foreach (var entry in pending.ToList())
            Drop(entry, null);
        return count;
    }

    private void Drop(McdfPending entry, string? why)
    {
        pending.Remove(entry);
        if (folders.Drop(entry.Load.Folder) is { } stuck)
            warn?.Invoke($"The MCDF files of spawn {entry.Actor.ObjectIndex} couldn't be deleted ({stuck}); the next load or unload clears them.");
        if (why == null)
            return;
        Last = new McdfResult(entry.Actor, entry.Load.Source, false, why);
        warn?.Invoke(why);
    }
}
