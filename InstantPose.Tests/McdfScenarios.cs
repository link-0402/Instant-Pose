using System.Buffers.Binary;
using System.Text;
using InstantPose.Game;
using InstantPose.Tests.Support;
using K4os.Compression.LZ4.Legacy;
using static InstantPose.Tests.Support.Assertions;

namespace InstantPose.Tests;

/// <summary>
/// MCDF files (P7.9) without the game: the reader on crafted files (well-formed; each header refusal; truncated, oversize and negative
/// lengths at and past each cap; bad hashes; every game path rule on file paths and swap targets; JSON of the wrong shape; Customize+ data
/// that isn't base64 or UTF-8); the extraction (files by position, a file without paths read past, a swap replacing a file's redirect); the
/// extraction path rule (a file's name never leaves its folder, the root must be named mcdf-temp, only import folders are ever dropped); each
/// game process's own folder, and which of the others a load clears; a whole compressed file through Inspect and Load, a corrupt, truncated or stopped one dropping its folder; and the queue spawns from a file
/// wait in.
/// </summary>
internal static class McdfScenarios
{
    public static void Run()
    {
        Scenarios.Run(WellFormed);
        Scenarios.Run(EmptyFields);
        Scenarios.Run(HeaderRefusals);
        Scenarios.Run(LengthCaps);
        Scenarios.Run(CountCaps);
        Scenarios.Run(Hashes);
        Scenarios.Run(GamePaths);
        Scenarios.Run(PathsInTheFile);
        Scenarios.Run(ShapeRefusals);
        Scenarios.Run(CustomizePlusData);
        Scenarios.Run(Truncated);
        Scenarios.Run(Extracted);
        Scenarios.Run(PathRule);
        Scenarios.Run(FolderRule);
        Scenarios.Run(ProcessFolders);
        Scenarios.Run(ProcessRunning);
        Scenarios.Run(CompressedRoundTrip);
        Scenarios.Run(CompressedRefusals);
        Scenarios.Run(QueueWaits);
        Scenarios.Run(QueueDrops);
    }

    // SHA-1 as Mare writes it (lower case) and BLAKE3 as Brio writes it (upper case).
    private const string Sha1 = "0123456789abcdef0123456789abcdef01234567";
    private const string Blake3 = "0123456789ABCDEF0123456789ABCDEF0123456789ABCDEF0123456789ABCDEF";

    private const string Sample = $$"""
        {
          "Description": "A look",
          "GlamourerData": "R0xBTQ==",
          "CustomizePlusData": "eyJCb25lcyI6e319",
          "ManipulationData": "META",
          "Files": [
            { "GamePaths": [ "Chara/Human/c0101/A.tex", "chara/b.tex" ], "Length": 3, "Hash": "{{Sha1}}" },
            { "GamePaths": [], "Length": 2, "Hash": "{{Blake3}}" },
            { "GamePaths": [ "chara/c.mdl" ], "Length": 4, "Hash": "{{Blake3}}" }
          ],
          "FileSwaps": [
            { "GamePaths": [ "chara/b.tex", "chara/d.tex" ], "FileSwapPath": "Chara/Swapped/E.tex" }
          ]
        }
        """;

    private static readonly byte[][] SampleFiles = [[1, 2, 3], [9, 9], [4, 5, 6, 7]];

    /// <summary>The decompressed stream as Brio and Mare write it: "MCDF", the version, the header's length, the header, the files.</summary>
    private static byte[] Raw(string json, params byte[][] files) => Raw(McdfFiles.Version, json, files);

    private static byte[] Raw(byte version, string json, params byte[][] files)
    {
        var text = Encoding.UTF8.GetBytes(json);
        return [.. Head(version, text.Length), .. text, .. files.SelectMany(file => file)];
    }

    private static byte[] Head(byte version, int length)
    {
        var head = new byte[9];
        BinaryPrimitives.WriteUInt32LittleEndian(head, McdfFiles.Magic);
        head[4] = version;
        BinaryPrimitives.WriteInt32LittleEndian(head.AsSpan(5), length);
        return head;
    }

    private static McdfHeader? Read(byte[] raw, out string? problem) => McdfFiles.ReadHeader(new MemoryStream(raw), out problem);

    private static McdfHeader? Read(string json, out string? problem) => Read(Raw(json), out problem);

    /// <summary>A header with only these files and swaps (JSON array bodies).</summary>
    private static string Json(string files = "", string swaps = "") => $$"""{ "Files": [ {{files}} ], "FileSwaps": [ {{swaps}} ] }""";

    private static string FileJson(string paths = "\"chara/a.tex\"", string length = "1", string hash = $"\"{Sha1}\"") =>
        $$"""{ "GamePaths": [ {{paths}} ], "Length": {{length}}, "Hash": {{hash}} }""";

    private static void Refused(string json, string expect, string name) => Refused(Raw(json), expect, name);

    private static void Refused(byte[] raw, string expect, string name)
    {
        var header = Read(raw, out var problem);
        Check(header == null && problem != null && problem.Contains(expect, StringComparison.Ordinal), $"{name} ({problem})");
    }

    private static void Accepted(string json, string name)
    {
        var header = Read(json, out var problem);
        Check(header != null && problem == null, $"{name}{(problem == null ? "" : $" ({problem})")}");
    }

    /// <summary>A root of the test's own, named as the plugin's is, under the temp folder.</summary>
    private static McdfFolders TestFolders() =>
        new(Path.Combine(Path.GetTempPath(), "InstantPose.Tests", Guid.NewGuid().ToString("N"), McdfFolders.LeafName));

    /// <summary>The test's root and the folder made for it.</summary>
    private static void CleanUp(McdfFolders folders)
    {
        var parent = Path.GetDirectoryName(folders.Root)!;
        if (Directory.Exists(parent))
            Directory.Delete(parent, true);
    }

    /// <summary>The bytes LZ4-compressed as Brio writes an MCDF.</summary>
    private static byte[] Compress(byte[] raw)
    {
        var output = new MemoryStream();
        using (var lz4 = new LZ4Stream(output, LZ4StreamMode.Compress, LZ4StreamFlags.HighCompression))
            lz4.Write(raw);
        return output.ToArray();
    }

    /// <summary>Every field read: text as it is, Customize+ decoded, paths in lower case, hashes in upper case, the stream left at the files.</summary>
    static void WellFormed()
    {
        var stream = new MemoryStream(Raw(Sample, SampleFiles));
        var header = McdfFiles.ReadHeader(stream, out var problem);
        Check(header != null && problem == null, $"well-formed: read ({problem})");
        if (header == null)
            return;
        Check(header is { Description: "A look", Glamourer: "R0xBTQ==", CustomizePlus: "{\"Bones\":{}}", Manipulations: "META" }, "well-formed: the text fields, Customize+ decoded");
        Check(header.Files.Count == 3 && header.Files[0].GamePaths.SequenceEqual(["chara/human/c0101/a.tex", "chara/b.tex"]) && header.Files[1].GamePaths.Count == 0 &&
              header.Files[0].Length == 3 && header.Files[2].Length == 4, "well-formed: the files, paths in lower case");
        Check(header.Files[0].Hash == Sha1.ToUpperInvariant() && header.Files[1].Hash == Blake3, "well-formed: SHA-1 and BLAKE3 hashes, kept in upper case");
        Check(header.Swaps.Count == 1 && header.Swaps[0].GamePaths.SequenceEqual(["chara/b.tex", "chara/d.tex"]) && header.Swaps[0].Target == "chara/swapped/e.tex",
            "well-formed: the swap, its target in lower case");
        Check(header.Bytes == 9 && header.Paths == 5, "well-formed: 9 bytes of files, 5 paths");
        Check(stream.Position == stream.Length - 9, "well-formed: the stream left at the first file's bytes");
        Check(McdfFiles.Verify(stream, header, out var trailing) == null && !trailing, "well-formed: the files walked, nothing after them");
    }

    /// <summary>Missing and null fields are empty; no Customize+ data is none.</summary>
    static void EmptyFields()
    {
        var header = Read("{}", out var problem);
        Check(header is { Description: "", Glamourer: "", CustomizePlus: null, Manipulations: "", Files.Count: 0, Swaps.Count: 0 } && problem == null, "empty: {} is an empty file");
        header = Read("""{ "Description": null, "GlamourerData": null, "CustomizePlusData": null, "ManipulationData": null, "Files": null, "FileSwaps": null }""", out problem);
        Check(header is { Description: "", CustomizePlus: null, Files.Count: 0, Swaps.Count: 0 } && problem == null, "empty: nulls are empty");
        header = Read(Json(FileJson(paths: "")), out problem);
        Check(header is { Files: [{ GamePaths.Count: 0 }] } && problem == null, "empty: a file with no game path is kept (read past)");
    }

    /// <summary>The magic, the version and the header length, each refused with why, before anything is allocated for the header.</summary>
    static void HeaderRefusals()
    {
        Refused([], "isn't an MCDF file", "header: an empty stream");
        Refused([.. "MCDX"u8, 1, 1, 0, 0, 0, (byte)'{'], "isn't an MCDF file", "header: the wrong magic");
        Refused([.. "MCD"u8], "isn't an MCDF file", "header: three bytes");
        Refused([.. "MCDF"u8], "ends before its version", "header: ends before the version");
        Refused(Raw(2, "{}"), "version is 2", "header: version 2");
        Refused(Raw(0, "{}"), "version is 0", "header: version 0");
        Refused([.. "MCDF"u8, 1, 2, 0], "ends before its header length", "header: ends inside the length");
        Refused([.. "MCDF"u8, 1, 2, 0, 0], "ends before its header length", "header: ends a byte before the length's last");
        Refused(Head(1, 0), "header length 0", "header: length 0");
        Refused(Head(1, -1), "header length -1", "header: length -1");
        Refused(Head(1, int.MinValue), "isn't valid", "header: the lowest length");
        Refused(Head(1, McdfFiles.MaxHeaderBytes + 1), "larger than 16 MB", "header: one byte over 16 MB");
        Refused(Head(1, int.MaxValue), "larger than 16 MB", "header: the largest length");
        Refused(Head(1, McdfFiles.MaxHeaderBytes), "ends inside its header (0 of 16777216 bytes)", "header: exactly 16 MB is read (and found missing)");
        Refused([.. Head(1, 10), .. "{}"u8], "ends inside its header (2 of 10 bytes)", "header: the JSON cut short");
        Refused([.. Head(1, 3), .. "{}"u8], "ends inside its header (2 of 3 bytes)", "header: the JSON a byte short");
        Refused(Raw("{"), "isn't valid JSON", "header: broken JSON");
        Refused(Raw("[]"), "isn't a JSON object", "header: an array");
        Refused(Raw("\"MCDF\""), "isn't a JSON object", "header: a string");
        Refused(Raw(new string('[', 20) + new string(']', 20)), "isn't valid JSON", "header: deeper than 16 levels");
    }

    /// <summary>A file's length: whole, not negative, at most 1 GB, all of them at most 8 GB; at the caps accepted.</summary>
    static void LengthCaps()
    {
        Accepted(Json(FileJson(length: "0")), "length: 0 accepted");
        Accepted(Json(FileJson(length: McdfFiles.MaxFileBytes.ToString())), "length: exactly 1 GB accepted");
        Refused(Json(FileJson(length: (McdfFiles.MaxFileBytes + 1).ToString())), "larger than 1 GB", "length: one byte over 1 GB");
        Refused(Json(FileJson(length: long.MaxValue.ToString())), "larger than 1 GB", "length: the largest");
        Refused(Json(FileJson(length: "-1")), "length -1 is negative", "length: -1");
        Refused(Json(FileJson(length: long.MinValue.ToString())), "is negative", "length: the lowest");
        Refused(Json(FileJson(length: "1.5")), "no whole-number Length", "length: a fraction");
        Refused(Json(FileJson(length: "99999999999999999999")), "no whole-number Length", "length: past a long");
        Refused(Json(FileJson(length: "\"3\"")), "no whole-number Length", "length: text");
        Refused(Json("""{ "GamePaths": [], "Hash": "x" }"""), "File 1 has no whole-number Length", "length: missing");
        var gigabyte = McdfFiles.MaxFileBytes.ToString();
        Accepted(Json(string.Join(",", Enumerable.Repeat(FileJson(length: gigabyte), 8))), "length: exactly 8 GB in all accepted");
        Refused(Json(string.Join(",", [.. Enumerable.Repeat(FileJson(length: gigabyte), 8), FileJson(length: "1")])), "add up to more than 8 GB",
            "length: one byte over 8 GB in all");
    }

    /// <summary>At most 20000 files, 20000 swaps and 1000 paths to an entry; at the caps accepted.</summary>
    static void CountCaps()
    {
        var file = FileJson(paths: "", length: "0");
        Accepted(Json(string.Join(",", Enumerable.Repeat(file, McdfFiles.MaxFiles))), "count: exactly 20000 files accepted");
        Refused(Json(string.Join(",", Enumerable.Repeat(file, McdfFiles.MaxFiles + 1))), "20001 files; the limit is 20000", "count: 20001 files");
        var swap = """{ "GamePaths": [], "FileSwapPath": "chara/a.tex" }""";
        Accepted(Json(swaps: string.Join(",", Enumerable.Repeat(swap, McdfFiles.MaxSwaps))), "count: exactly 20000 swaps accepted");
        Refused(Json(swaps: string.Join(",", Enumerable.Repeat(swap, McdfFiles.MaxSwaps + 1))), "20001 swaps; the limit is 20000", "count: 20001 swaps");
        string Paths(int count) => string.Join(",", Enumerable.Range(0, count).Select(i => $"\"chara/{i}.tex\""));
        Accepted(Json(FileJson(paths: Paths(McdfFiles.MaxPathsPerEntry))), "count: exactly 1000 paths to a file accepted");
        Refused(Json(FileJson(paths: Paths(McdfFiles.MaxPathsPerEntry + 1))), "1001 game paths in file 1; the limit is 1000", "count: 1001 paths to a file");
        Refused(Json(swaps: $$"""{ "GamePaths": [ {{Paths(McdfFiles.MaxPathsPerEntry + 1)}} ], "FileSwapPath": "chara/a.tex" }"""), "game paths in swap 1",
            "count: 1001 paths to a swap");
    }

    /// <summary>Exactly 40 or 64 hex digits, in either case; anything else, a path above all, refused.</summary>
    static void Hashes()
    {
        Check(McdfFiles.IsHash(Sha1) && McdfFiles.IsHash(Sha1.ToUpperInvariant()) && McdfFiles.IsHash(Blake3) && McdfFiles.IsHash(Blake3.ToLowerInvariant()),
            "hash: 40 and 64 hex digits in either case");
        foreach (var (hash, why) in new (string?, string)[]
                 {
                     (null, "null"), ("", "empty"), (Sha1[..39], "39 digits"), (Sha1 + "0", "41 digits"), (Blake3[..63], "63 digits"), (Blake3 + "0", "65 digits"),
                     (Sha1[..39] + "g", "a g"), (Sha1[..39] + " ", "a space"), ("../../../../../../../../../../windows/a.dll"[..40], "a path"),
                     (Sha1[..36] + ".tex", "an extension"), (Blake3[..62] + "\\a", "a backslash"), (Sha1[..39] + "\u0661", "an Arabic digit"),
                 })
            Check(!McdfFiles.IsHash(hash), $"hash refused: {why}");
        Refused(Json(FileJson(hash: "\"../a.tex\"")), "File 1's hash isn't 40 or 64 hex digits", "hash: a path in the file");
        Refused(Json(FileJson(hash: "\"\"")), "hash isn't 40 or 64", "hash: empty in the file");
        Refused(Json("""{ "GamePaths": [], "Length": 0 }"""), "hash isn't 40 or 64", "hash: missing in the file");
        Refused(Json(FileJson(hash: "40")), "Its Hash isn't text", "hash: a number in the file");
    }

    /// <summary>Each reason a game path is refused, in order, and the paths taken (lower case).</summary>
    static void GamePaths()
    {
        foreach (var (raw, why) in new (string?, string)[]
                 {
                     (null, "is empty"), ("", "is empty"), ("chara/" + new string('a', 255), "is longer than 260 characters"),
                     ("chara/\u00e9.tex", "outside printable ASCII"), ("chara/a\tb.tex", "outside printable ASCII"), ("chara/a\0.tex", "outside printable ASCII"),
                     ("chara/a\u007f.tex", "outside printable ASCII"), ("chara/\u2215a.tex", "outside printable ASCII"),
                     ("chara\\a.tex", "uses a backslash"), ("..\\a.tex", "uses a backslash"), ("\\\\server\\share\\a.tex", "uses a backslash"),
                     ("c:/windows/a.dll", "names a drive"), ("C:a.tex", "names a drive"), ("chara/a.tex:stream", "names a drive"),
                     ("chara/a?.tex", "Windows refuses"), ("chara/*.tex", "Windows refuses"), ("chara/a|b.tex", "Windows refuses"),
                     ("chara/<a>.tex", "Windows refuses"), ("chara/\"a\".tex", "Windows refuses"),
                     ("/chara/a.tex", "is rooted"), ("//server/share/a.tex", "is rooted"),
                     ("chara//a.tex", "has an empty folder name"), ("chara/a.tex/", "has an empty folder name"),
                     ("../a.tex", "climbs out of its folder"), ("chara/../../a.tex", "climbs out of its folder"), ("chara/..", "climbs out of its folder"),
                     ("..", "climbs out of its folder"), ("./a.tex", "has a '.' folder"), ("chara/./a.tex", "has a '.' folder"),
                 })
            Check(McdfFiles.GamePathProblem(raw, out var path) is { } problem && problem.Contains(why, StringComparison.Ordinal) && path == string.Empty,
                $"game path refused: \"{raw?.Replace("\0", "\\0")}\" {why}");
        foreach (var (raw, expect) in new[]
                 {
                     ("Chara/Human/C0101/Obj/Body/B0001/Texture/C0101b0001_N.tex", "chara/human/c0101/obj/body/b0001/texture/c0101b0001_n.tex"),
                     ("chara/" + new string('A', 254), "chara/" + new string('a', 254)), ("a", "a"), ("chara/...tex", "chara/...tex"), ("chara/..a/b.tex", "chara/..a/b.tex"),
                     ("chara/a b.tex", "chara/a b.tex"),
                 })
            Check(McdfFiles.GamePathProblem(raw, out var path) == null && path == expect, $"game path taken: \"{raw[..Math.Min(raw.Length, 40)]}\" as lower case");
    }

    /// <summary>The path rule on a file's paths and a swap's paths and target, the whole file refused with the entry and the reason.</summary>
    static void PathsInTheFile()
    {
        Refused(Json(FileJson(paths: "\"../../plugins/a.dll\"")), "File 1's game path \"../../plugins/a.dll\" climbs out of its folder", "paths: .. in a file");
        Refused(Json(FileJson() + "," + FileJson(paths: "\"/chara/a.tex\"")), "File 2's game path \"/chara/a.tex\" is rooted", "paths: rooted in the second file");
        Refused(Json(FileJson(paths: "\"c:/windows/a.dll\"")), "names a drive", "paths: a drive in a file");
        Refused(Json(FileJson(paths: "\"chara\\\\a.tex\"")), "uses a backslash", "paths: a backslash in a file");
        Refused(Json(FileJson(paths: "3")), "File 1 has a game path that isn't text", "paths: a number");
        Refused(Json(FileJson(paths: "null")), "File 1 has a game path that isn't text", "paths: null");
        Refused(Json(swaps: """{ "GamePaths": [ "chara/a.tex" ], "FileSwapPath": "../../a.tex" }"""), "Swap 1's target \"../../a.tex\" climbs out of its folder",
            "paths: a swap target climbing out");
        Refused(Json(swaps: """{ "GamePaths": [ "chara/a.tex" ], "FileSwapPath": "C:/Users/a.tex" }"""), "Swap 1's target \"C:/Users/a.tex\" names a drive",
            "paths: a swap target on a drive");
        Refused(Json(swaps: """{ "GamePaths": [ "chara/a.tex" ], "FileSwapPath": "/a.tex" }"""), "target \"/a.tex\" is rooted", "paths: a rooted swap target");
        Refused(Json(swaps: """{ "GamePaths": [ "chara/a.tex" ] }"""), "Swap 1's target \"\" is empty", "paths: a swap without a target");
        Refused(Json(swaps: """{ "GamePaths": [ "../a.tex" ], "FileSwapPath": "chara/a.tex" }"""), "Swap 1's game path \"../a.tex\" climbs", "paths: a swap's own path");
        var header = Read(Json(FileJson(paths: $"\"{new string('a', 300)}\"")), out var problem);
        Check(header == null && problem != null && problem.Contains("\"" + new string('a', 80) + "...\" is longer", StringComparison.Ordinal),
            "paths: a long path shown cut to 80 characters");
        header = Read(Json(FileJson(paths: "\"a\\u0001b\"")), out problem);
        Check(header == null && problem != null && problem.Contains("\"a?b\" has a character outside", StringComparison.Ordinal), "paths: a control character shown as ?");
    }

    /// <summary>Fields of the wrong type are refused with the field's name.</summary>
    static void ShapeRefusals()
    {
        Refused("""{ "Description": 3 }""", "Its Description isn't text", "shape: a number description");
        Refused("""{ "GlamourerData": {} }""", "Its GlamourerData isn't text", "shape: an object look");
        Refused("""{ "CustomizePlusData": [] }""", "Its CustomizePlusData isn't text", "shape: an array profile");
        Refused("""{ "ManipulationData": true }""", "Its ManipulationData isn't text", "shape: a boolean meta");
        Refused("""{ "Files": {} }""", "Its Files isn't a JSON array", "shape: Files an object");
        Refused("""{ "FileSwaps": "x" }""", "Its FileSwaps isn't a JSON array", "shape: FileSwaps text");
        Refused(Json("3"), "File 1 isn't a JSON object", "shape: a file a number");
        Refused(Json(swaps: "[]"), "Swap 1 isn't a JSON object", "shape: a swap an array");
        Refused(Json("""{ "GamePaths": "chara/a.tex", "Length": 1, "Hash": "x" }"""), "Its GamePaths isn't a JSON array", "shape: GamePaths text");
        Refused(Json(swaps: """{ "GamePaths": [], "FileSwapPath": 3 }"""), "Its FileSwapPath isn't text", "shape: a number swap target");
    }

    /// <summary>Customize+ data: base64 of UTF-8 text, decoded; anything else refused; empty text is none.</summary>
    static void CustomizePlusData()
    {
        Refused("""{ "CustomizePlusData": "not base64!" }""", "Customize+ data isn't base64", "customize+: not base64");
        Refused($$"""{ "CustomizePlusData": "{{Convert.ToBase64String([0xFF, 0xFE, 0x41])}}" }""", "Customize+ data isn't UTF-8 text", "customize+: not UTF-8");
        Refused($$"""{ "CustomizePlusData": "{{Convert.ToBase64String([0xC3])}}" }""", "isn't UTF-8 text", "customize+: a cut UTF-8 sequence");
        var header = Read($$"""{ "CustomizePlusData": "{{Convert.ToBase64String(Encoding.UTF8.GetBytes("{\"N\":\"\u00e9\"}"))}}" }""", out _);
        Check(header?.CustomizePlus == "{\"N\":\"\u00e9\"}", "customize+: UTF-8 decoded");
        header = Read("""{ "CustomizePlusData": "" }""", out _);
        Check(header is { CustomizePlus: null }, "customize+: empty is none");
    }

    /// <summary>A file cut short is refused with where; bytes after the last file are reported.</summary>
    static void Truncated()
    {
        var full = Raw(Sample, SampleFiles);
        foreach (var (cut, expect) in new[]
                 {
                     (1, "ends inside file 3 (3 of 4 bytes)"), (4, "ends inside file 3 (0 of 4 bytes)"), (5, "ends inside file 2 (1 of 2 bytes)"),
                     (9, "ends inside file 1 (0 of 3 bytes)"),
                 })
        {
            var stream = new MemoryStream(full[..^cut]);
            var header = McdfFiles.ReadHeader(stream, out _)!;
            Check(McdfFiles.Verify(stream, header, out _) is { } problem && problem.Contains(expect, StringComparison.Ordinal), $"truncated: cut {cut}, {expect}");
        }
        var longer = new MemoryStream([.. full, 0]);
        var read = McdfFiles.ReadHeader(longer, out _)!;
        Check(McdfFiles.Verify(longer, read, out var trailing) == null && trailing, "truncated: a byte after the last file is trailing");
        var folders = TestFolders();
        var folder = folders.Create();
        var cutStream = new MemoryStream(full[..^1]);
        var cutHeader = McdfFiles.ReadHeader(cutStream, out _)!;
        Check(McdfFiles.Extract(cutStream, cutHeader, folder, CancellationToken.None, out _) is { } why && why.Contains("file 3 (3 of 4 bytes)", StringComparison.Ordinal),
            "truncated: the extraction stops with where, a byte short");
        CleanUp(folders);
    }

    /// <summary>Files written by position, exactly as long as the header says; a file with no paths read past; a swap replaces a file's redirect.</summary>
    static void Extracted()
    {
        var folders = TestFolders();
        var folder = folders.Create();
        var stream = new MemoryStream(Raw(Sample, SampleFiles));
        var header = McdfFiles.ReadHeader(stream, out _)!;
        var problem = McdfFiles.Extract(stream, header, folder, CancellationToken.None, out var redirects);
        var first = Path.Combine(folder, "00000.tmp");
        var third = Path.Combine(folder, "00002.tmp");
        Check(problem == null && Directory.GetFiles(folder).Length == 2 && File.ReadAllBytes(first).SequenceEqual(SampleFiles[0]) &&
              File.ReadAllBytes(third).SequenceEqual(SampleFiles[2]) && !File.Exists(Path.Combine(folder, "00001.tmp")),
            "extract: two files by position, the one without paths read past");
        Check(redirects.Count == 4 && redirects["chara/human/c0101/a.tex"] == first && redirects["chara/c.mdl"] == third && redirects["chara/b.tex"] == "chara/swapped/e.tex" &&
              redirects["chara/d.tex"] == "chara/swapped/e.tex", "extract: each path to its file, the swap's paths to its target, the swap last");
        File.WriteAllBytes(first, [7, 7, 7, 7, 7, 7]);
        stream.Position = 0;
        header = McdfFiles.ReadHeader(stream, out _)!;
        McdfFiles.Extract(stream, header, folder, CancellationToken.None, out _);
        Check(File.ReadAllBytes(first).SequenceEqual(SampleFiles[0]), "extract: a file already there is truncated to the header's length");
        var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        stream.Position = 0;
        header = McdfFiles.ReadHeader(stream, out _)!;
        Assertions.Check(Throws<OperationCanceledException>(() => McdfFiles.Extract(stream, header, folder, cancelled.Token, out _)), "extract: a stop is honoured");
        CleanUp(folders);
    }

    private static bool Throws<T>(Action action) where T : Exception
    {
        try { action(); }
        catch (T) { return true; }
        return false;
    }

    /// <summary>A file's name is its position under the folder, never outside it.</summary>
    static void PathRule()
    {
        var folder = Path.Combine(Path.GetTempPath(), "InstantPose.Tests", "rule", McdfFolders.LeafName, "abc");
        Check(McdfFiles.FileIn(folder, 0) == Path.Combine(Path.GetFullPath(folder), "00000.tmp") && McdfFiles.FileIn(folder, 12345) == Path.Combine(folder, "12345.tmp"),
            "path rule: the position, five digits");
        Check(McdfFiles.FileIn(folder, 123456)?.EndsWith("123456.tmp", StringComparison.Ordinal) == true, "path rule: past five digits still inside");
        Check(McdfFiles.FileIn(folder, -1) == null, "path rule: a negative position has no file");
        Check(McdfFolders.Inside(folder, Path.Combine(folder, "a.tmp")) && McdfFolders.Inside(folder + Path.DirectorySeparatorChar, Path.Combine(folder, "x", "a.tmp")),
            "path rule: inside the folder, a trailing separator or not");
        Check(!McdfFolders.Inside(folder, folder) && !McdfFolders.Inside(folder, folder + Path.DirectorySeparatorChar), "path rule: the folder itself isn't inside");
        Check(!McdfFolders.Inside(folder, folder + "d" + Path.DirectorySeparatorChar + "a.tmp"), "path rule: a sibling sharing the name's start isn't inside");
        Check(!McdfFolders.Inside(folder, Path.Combine(folder, "..", "a.tmp")) && !McdfFolders.Inside(folder, Path.Combine(folder, "x", "..", "..", "a.tmp")),
            "path rule: .. out of the folder isn't inside");
        Check(!McdfFolders.Inside(folder, @"C:\Windows\a.dll") && !McdfFolders.Inside(folder, @"\\server\share\a.tmp"), "path rule: another drive or a share isn't inside");
        Check(McdfFolders.Inside(folder.ToUpperInvariant(), Path.Combine(folder, "a.tmp")), "path rule: Windows paths compared without case");
    }

    /// <summary>The root must be named mcdf-temp; only folders directly in it are dropped; Clear removes the root.</summary>
    static void FolderRule()
    {
        Reject(() => _ = new McdfFolders(Path.Combine(Path.GetTempPath(), "InstantPose.Tests")), "folders: a root not named mcdf-temp");
        Reject(() => _ = new McdfFolders(@"C:\"), "folders: a drive's root");
        Reject(() => _ = new McdfFolders(Path.Combine(Path.GetTempPath(), "mcdf-temp", "..")), "folders: mcdf-temp then ..");
        Check(new McdfFolders(Path.Combine(Path.GetTempPath(), "x", "MCDF-Temp") + Path.DirectorySeparatorChar).Root.EndsWith("MCDF-Temp", StringComparison.Ordinal),
            "folders: the name in any case, a trailing separator trimmed");
        var folders = TestFolders();
        Check(folders.Count == 0 && folders.Clear() == null, "folders: none before the first, clearing nothing is fine");
        var a = folders.Create();
        var b = folders.Create();
        Check(a != b && folders.Owns(a) && folders.Owns(b + Path.DirectorySeparatorChar) && folders.Count == 2 && Path.GetDirectoryName(a) == folders.Root,
            "folders: each import its own folder directly in the root");
        var nested = Path.Combine(a, "deeper");
        Directory.CreateDirectory(nested);
        var parent = Path.GetDirectoryName(folders.Root)!;
        var outside = Path.Combine(parent, "outside");
        Directory.CreateDirectory(outside);
        File.WriteAllBytes(Path.Combine(outside, "keep.bin"), [1]);
        foreach (var (folder, what) in new[] { (folders.Root, "the root"), (parent, "its parent"), (nested, "a folder deeper"), (outside, "a sibling"), (Path.Combine(a, ".."), "an import then ..") })
            Check(folders.Drop(folder) is { } why && why.Contains("left alone", StringComparison.Ordinal) && Directory.Exists(folder), $"folders: {what} isn't dropped");
        File.WriteAllBytes(Path.Combine(a, "00000.tmp"), [1]);
        Check(folders.Drop(a) == null && !Directory.Exists(a) && Directory.Exists(b) && folders.Count == 1, "folders: an import dropped with its files, the other kept");
        Check(folders.Drop(a) == null, "folders: dropping one already gone is fine");
        Check(folders.Clear() == null && !Directory.Exists(folders.Root) && File.Exists(Path.Combine(outside, "keep.bin")) && folders.Count == 0,
            "folders: Clear removes the root and nothing beside it");
        CleanUp(folders);
    }

    /// <summary>
    /// Two clients at once: a load clears its own folder and those of processes that are gone, never a running one's or a folder it can't read
    /// the name of; the folder shared before goes only while no other client runs; an unload takes only its own.
    /// </summary>
    static void ProcessFolders()
    {
        var parent = Path.Combine(Path.GetTempPath(), "InstantPose.Tests", Guid.NewGuid().ToString("N"));
        string Import(McdfFolders folders)
        {
            var folder = folders.Create();
            File.WriteAllBytes(Path.Combine(folder, "00000.tmp"), [1]);
            return folder;
        }
        // Process 40 runs, but started later than the one its folder names.
        bool Running(int pid, long started) => (pid, started) is (10, 111) or (20, 222) or (40, 999);
        var own = McdfProcessFolders.For(parent, 10, 111);
        var other = McdfProcessFolders.For(parent, 20, 222);
        Check(own.Root == Path.Combine(parent, "10-111", McdfFolders.LeafName) && other.Root != own.Root, "process folders: each process has its own, under its id and start time");
        Check(McdfProcessFolders.ClearLeft(parent, own, Running, () => true).Count == 0 && !Directory.Exists(parent), "process folders: nothing there yet, nothing to clear");

        Import(own);
        var used = Import(other);
        var gone = Import(McdfProcessFolders.For(parent, 30, 333));
        var reused = Import(McdfProcessFolders.For(parent, 40, 444));
        var shared = Import(new McdfFolders(Path.Combine(parent, McdfFolders.LeafName)));
        string[] unknown = ["notes", "12-abc", "-5-6", "+7-8", "9-10-11", "12"];
        foreach (var name in unknown)
            Import(new McdfFolders(Path.Combine(parent, name, McdfFolders.LeafName)));
        var problems = McdfProcessFolders.ClearLeft(parent, own, Running, () => false);
        Check(File.Exists(Path.Combine(used, "00000.tmp")), "process folders: a load leaves a running client's files");
        Check(!Directory.Exists(Path.GetDirectoryName(own.Root)), "process folders: a load clears what its own process left (a hot reload)");
        Check(!Directory.Exists(gone) && !Directory.Exists(Path.Combine(parent, "30-333")) && !Directory.Exists(Path.Combine(parent, "40-444")) && !Directory.Exists(reused),
            "process folders: a load clears the folders of processes that are gone, one whose id was given to another too");
        Check(unknown.All(name => Directory.GetDirectories(Path.Combine(parent, name, McdfFolders.LeafName)).Length == 1), "process folders: a folder with another name is left alone");
        Check(Directory.Exists(shared) && problems.Count == 0, "process folders: the folder shared before stays while another client runs");
        McdfProcessFolders.ClearLeft(parent, own, Running, () => true);
        Check(!Directory.Exists(Path.GetDirectoryName(shared)) && Directory.Exists(used), "process folders: the folder shared before goes once no other client runs");

        Import(own);
        Check(McdfProcessFolders.Clear(own) == null && !Directory.Exists(Path.Combine(parent, "10-111")) && Directory.Exists(used),
            "process folders: an unload takes its own folder and the one above it, nothing else");
        Check(McdfProcessFolders.Clear(own) == null, "process folders: clearing one already gone is fine");
        Import(own);
        var beside = Path.Combine(parent, "10-111", "keep.bin");
        Directory.CreateDirectory(Path.GetDirectoryName(beside)!);
        File.WriteAllBytes(beside, [1]);
        Check(McdfProcessFolders.Clear(own) != null && !Directory.Exists(own.Root) && File.Exists(beside), "process folders: a file beside the MCDF folder is never deleted with it");
        using (File.Open(Path.Combine(Import(McdfProcessFolders.For(parent, 30, 333)), "00000.tmp"), FileMode.Open, FileAccess.Read, FileShare.None))
            Check(McdfProcessFolders.ClearLeft(parent, McdfProcessFolders.For(parent, 20, 222), Running, () => true).Count == 1, "process folders: one that can't be deleted is reported");
        Directory.Delete(parent, true);
    }

    /// <summary>A process runs only while its id and start time both match.</summary>
    static void ProcessRunning()
    {
        using var self = System.Diagnostics.Process.GetCurrentProcess();
        var started = self.StartTime.ToFileTimeUtc();
        Check(McdfProcessFolders.Running(self.Id, started) && !McdfProcessFolders.Running(self.Id, started + 1),
            "process folders: this process runs; one of the same id started at another time doesn't");
        // Process ids are never negative.
        Check(!McdfProcessFolders.Running(-1, started), "process folders: an id no process has doesn't run");
    }

    /// <summary>A whole file compressed as Brio writes it: inspected without writing, then loaded into a new import folder.</summary>
    static void CompressedRoundTrip()
    {
        var folders = TestFolders();
        var file = Path.Combine(Path.GetDirectoryName(folders.Root)!, "look.mcdf");
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllBytes(file, Compress(Raw(Sample, SampleFiles)));
        var header = McdfFiles.Inspect(file, out var problem, out var trailing);
        Check(header is { Files.Count: 3, Swaps.Count: 1 } && problem == null && !trailing && folders.Count == 0, $"compressed: inspected, nothing written ({problem})");
        var load = McdfFiles.Load(file, folders, CancellationToken.None, out problem);
        Check(load != null && problem == null && load.Source == "look.mcdf" && folders.Owns(load.Folder) && load.Redirects.Count == 4 &&
              File.ReadAllBytes(load.Redirects["chara/c.mdl"]).SequenceEqual(SampleFiles[2]) && McdfFolders.Inside(load.Folder, load.Redirects["chara/c.mdl"]),
            $"compressed: loaded into an import folder ({problem})");
        File.WriteAllBytes(file, Compress(Raw(Sample, [.. SampleFiles, [0, 0]])));
        Check(McdfFiles.Inspect(file, out _, out trailing) != null && trailing, "compressed: bytes after the files reported");
        CleanUp(folders);
    }

    /// <summary>Refused files leave no folder: a bad header makes none, a cut, corrupt or stopped one drops its own.</summary>
    static void CompressedRefusals()
    {
        var folders = TestFolders();
        var parent = Path.GetDirectoryName(folders.Root)!;
        Directory.CreateDirectory(parent);
        var file = Path.Combine(parent, "bad.mcdf");
        void Expect(byte[] bytes, string expect, string name, CancellationToken token = default)
        {
            File.WriteAllBytes(file, bytes);
            var load = McdfFiles.Load(file, folders, token, out var problem);
            Check(load == null && problem != null && problem.Contains(expect, StringComparison.Ordinal) && folders.Count == 0, $"compressed refused: {name} ({problem})");
        }
        Expect(Compress(Raw(2, "{}")), "version is 2", "version 2");
        Expect(Compress(Raw(Json(FileJson(paths: "\"../a.tex\"")))), "climbs out", "a path climbing out");
        var full = Raw(Sample, SampleFiles);
        Expect(Compress(full[..^2]), "ends inside file 3", "the files cut short");
        var compressed = Compress(full);
        Expect(compressed[..(compressed.Length / 2)], "", "the compressed stream cut in half");
        Expect([.. "MCDF"u8, 1, 2, 0, 0, 0, (byte)'{', (byte)'}'], "", "not compressed at all");
        var noise = new byte[4096];
        new Random(7).NextBytes(noise);
        Expect(noise, "", "noise");
        var stopped = new CancellationTokenSource();
        stopped.Cancel();
        Expect(compressed, "was cancelled", "a stopped read", stopped.Token);
        var inspected = McdfFiles.Inspect(Path.Combine(parent, "missing.mcdf"), out var problem, out _);
        Check(inspected == null && problem != null && problem.Contains("Couldn't read the MCDF file", StringComparison.Ordinal), "compressed refused: a missing file");
        CleanUp(folders);
    }

    private static McdfLoad LoadIn(McdfFolders folders, string source = "look.mcdf") =>
        new(source, new McdfHeader("", "", null, "", [], []), folders.Create(), new Dictionary<string, string>());

    /// <summary>A spawn's file waits until it has settled, then goes on once; the outcome kept.</summary>
    static void QueueWaits()
    {
        var folders = TestFolders();
        var settled = new Dictionary<int, bool?> { [202] = false };
        var applied = new List<(int, string)>();
        var warnings = new List<string>();
        var queue = new McdfQueue(folders, actor => settled[actor.ObjectIndex], (index, load) =>
        {
            applied.Add((index, load.Source));
            return (true, index == 203 ? "no Glamourer" : null);
        }, warnings.Add);
        var spawn = new LookActor(202, 0x2000);
        var load = LoadIn(folders);
        queue.Queue(spawn, load);
        queue.Step();
        queue.Step();
        Check(applied.Count == 0 && queue.Waiting(202) && !queue.Waiting(203) && queue.Pending[0].Frames == 2 && Directory.Exists(load.Folder), "queue: waits while the spawn settles");
        settled[202] = true;
        queue.Step();
        queue.Step();
        Check(applied.SequenceEqual([(202, "look.mcdf")]) && !queue.Waiting(202) && queue.Last == new McdfResult(spawn, "look.mcdf", true, null) && warnings.Count == 0 &&
              Directory.Exists(load.Folder), "queue: applied once when settled, the folder handed on");
        settled[203] = true;
        queue.Queue(new LookActor(203, 0x3000), LoadIn(folders, "other.mcdf"));
        queue.Step();
        Check(queue.Last is { Applied: true, Problem: "no Glamourer" } && warnings.SequenceEqual(["Spawn 203: no Glamourer"]), "queue: what was left out is kept and warned");
        CleanUp(folders);
    }

    /// <summary>An entry goes with its folder when its spawn goes, waits too long, is replaced, the tracker drops it or an exit clears all.</summary>
    static void QueueDrops()
    {
        var folders = TestFolders();
        var settled = new Dictionary<int, bool?> { [202] = false, [203] = false, [204] = false };
        var applied = 0;
        var warnings = new List<string>();
        var queue = new McdfQueue(folders, actor => settled[actor.ObjectIndex], (_, _) =>
        {
            applied++;
            return (true, null);
        }, warnings.Add);
        var gone = LoadIn(folders);
        queue.Queue(new LookActor(202, 0x2000), gone);
        settled[202] = null;
        queue.Step();
        Check(!queue.Waiting(202) && !Directory.Exists(gone.Folder) && queue.Last is { Applied: false, Problem: not null } && warnings.Count == 1 && applied == 0,
            "queue: a spawn no longer ours drops its file and folder, with why");
        var slow = LoadIn(folders);
        queue.Queue(new LookActor(203, 0x3000), slow);
        for (var i = 0; i < McdfQueue.MaxWaitFrames; i++)
            queue.Step();
        Check(queue.Waiting(203) && Directory.Exists(slow.Folder), "queue: still waiting at the last frame");
        queue.Step();
        Check(!queue.Waiting(203) && !Directory.Exists(slow.Folder) && queue.Last?.Problem?.Contains("1500 frames", StringComparison.Ordinal) == true && applied == 0,
            "queue: past 1500 frames dropped with its folder");
        var first = LoadIn(folders, "first.mcdf");
        var second = LoadIn(folders, "second.mcdf");
        queue.Queue(new LookActor(204, 0x4000), first);
        queue.Queue(new LookActor(204, 0x4000), second);
        Check(queue.Pending.Count == 1 && queue.Pending[0].Load == second && !Directory.Exists(first.Folder) && Directory.Exists(second.Folder),
            "queue: a second file for the same spawn replaces the first, its folder dropped");
        queue.ActorGone(204);
        Check(queue.Pending.Count == 0 && !Directory.Exists(second.Folder), "queue: the tracker's drop takes the folder");
        var one = LoadIn(folders);
        var two = LoadIn(folders);
        queue.Queue(new LookActor(202, 0x2000), one);
        queue.Queue(new LookActor(203, 0x3000), two);
        Check(queue.Clear() == 2 && queue.Pending.Count == 0 && folders.Count == 0 && applied == 0, "queue: an exit clears every entry and folder");
        CleanUp(folders);
    }
}
