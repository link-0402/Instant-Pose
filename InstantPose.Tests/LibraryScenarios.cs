using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Numerics;
using System.Text;
using System.Text.Json;
using InstantPose.Game;
using InstantPose.Posing;
using InstantPose.Tests.Support;
using InstantPose.Windows;

namespace InstantPose.Tests;

/// <summary>
/// The pose library and the autosave (P2.3a): folders read as Instant Edit's pose browser reads them (its <c>PoseFileFixture.Library</c>
/// cases), favourites kept by the path relative to their library folder, tags read for a write time and found by the search, details
/// written into a pose with its bones untouched, and the autosave's due actors, safe file names and pruning.
/// </summary>
internal static class LibraryScenarios
{
    /// <summary>Called by nothing but <see cref="WarmUpCompilesAhead"/>, which counts what its first call compiles.</summary>
    private abstract class WarmSample
    {
        public static int Call() => Doubled([1, 2, 3]) + Inner.Three();

        private static int Doubled(int[] values)
        {
            Func<int, int> twice = value => value * 2;
            var sum = 0;
            foreach (var value in values)
                sum += twice(value);
            return sum;
        }

        public abstract void Nothing();

        public static T Same<T>(T value) => value;

        private static class Inner
        {
            public static int Three() => 3;
        }
    }

    private static class ColdSample
    {
        public static int Call() => One() + One();

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        private static int One() => 1;
    }

    private static void WarmUpCompilesAhead()
    {
        using var stopped = new CancellationTokenSource();
        stopped.Cancel();
        Assertions.Check(MethodWarmUp.Compile([typeof(WarmSample)], stopped.Token) == 0, "Stopped, the warm-up compiles nothing");

        // The lambda's class and the nested class count too; the abstract and the generic method don't, and don't throw.
        var compiled = MethodWarmUp.Compile([typeof(WarmSample)], CancellationToken.None);
        Assertions.Check(compiled >= 5, $"Every method of a type and of its nested types is compiled ({compiled})");

        var warm = CompiledBy(WarmSample.Call, out var nine);
        var cold = CompiledBy(ColdSample.Call, out _);
        Assertions.Check(nine == 15 && warm == 0 && cold > 0, $"The first call after a warm-up compiles nothing ({warm}; without one {cold})");

        static long CompiledBy(Func<int> call, out int result)
        {
            var before = System.Runtime.JitInfo.GetCompiledMethodCount(currentThread: true);
            result = call();
            return System.Runtime.JitInfo.GetCompiledMethodCount(currentThread: true) - before;
        }
    }

    public static void Run()
    {
        Scenarios.Run(LibraryFolders);
        Scenarios.Run(FolderThumbnailRule);
        Scenarios.Run(RecycleBinRefusesGone);
        Scenarios.Run(EmbeddedImages);
        Scenarios.Run(EmbeddedImagesUnreadable);
        Scenarios.Run(ImagesOfAFile);
        Scenarios.Run(ImageSizes);
        Scenarios.Run(ImagesTooLarge);
        Scenarios.Run(FavouritesByRelativePath);
        Scenarios.Run(FavouritesAndTagsInSearch);
        Scenarios.Run(PinnedFoldersSorted);
        Scenarios.Run(PinsBySavedKey);
        Scenarios.Run(TagCacheByWriteTime);
        Scenarios.Run(TagsRead);
        Scenarios.Run(DetailsKeepTheBones);
        Scenarios.Run(AutoSaveDueOnChange);
        Scenarios.Run(AutoSaveFileNames);
        Scenarios.Run(AutoSavePruning);
        Scenarios.Run(AutoSaveKeepAndTestFolder);
        Scenarios.Run(AutoSaveWhileDriven);
        Scenarios.Run(AutoSaveAfterTheHoldLapsed);
        Scenarios.Run(AutoSaveRecycles);
        Scenarios.Run(WarmUpCompilesAhead);
        Scenarios.Run(SavedKeysIgnoreBridgeFolders);
        Scenarios.Run(RaceFolderLabels);
        Scenarios.Run(RandomPoseRaceFolders);
    }

    static byte[] Json(string text, bool bom = false) => [.. bom ? new byte[] { 0xEF, 0xBB, 0xBF } : [], .. Encoding.UTF8.GetBytes(text)];

    /// <summary>The autosave prune's discard here: a delete, so nothing lands in your Recycle Bin.</summary>
    internal static void Delete(string folder) => Directory.Delete(folder, true);

    /// <summary>A folder in the temp folder for one scenario, deleted after it.</summary>
    static void InTemp(Action<string> run)
    {
        var root = Path.Combine(Path.GetTempPath(), "InstantPoseLibrary-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            run(root);
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    static string Make(string root, string relative, string text = "{}")
    {
        // The full path, with Windows's separators, as the scan gives it.
        var path = Path.GetFullPath(Path.Combine(root, relative));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        return path;
    }

    static string PoseText(params string[] tags) =>
        "{\"Tags\":[" + string.Join(",", tags.Select(tag => $"\"{tag}\"")) +
        """],"Bones":{"j_kosi":{"Position":"0, 1, 0","Rotation":"0, 0, 0, 1","Scale":"1, 1, 1"}}}""";

    // ---- Instant Edit's library cases ----

    static void LibraryFolders() => InTemp(root =>
    {
        Make(root, "Pack A/Pack A.png");
        Make(root, "Pack A/x.pose");
        Make(root, "Pack A/y.pose");
        Make(root, "Pack A/y.jpg");
        Make(root, "Lone/only.png");
        Make(root, "Lone/p.pose");
        Make(root, "solo/z.pose");
        Make(root, "[Tag] Last/w.pose");
        Make(root, "top.pose");
        Make(root, "notes.txt");

        var top = PoseLibrary.List(root, CancellationToken.None);
        Assertions.Check(top.Select(entry => entry.Name).SequenceEqual(["Lone", "Pack A", "solo", "[Tag] Last", "top"]) &&
                         top.Take(4).All(entry => entry.Folder) && !top[4].Folder,
            "library: a folder lists its folders, then its poses, each in name order and brackets last");
        Assertions.Check(top[0].Own?.EndsWith("only.png") == true && top[1].Own?.EndsWith("Pack A.png") == true && top[2].Own == null,
            "library: a folder's picture is the image named like it, or the only one in it");
        var pack = PoseLibrary.List(Path.Combine(root, "Pack A"), CancellationToken.None);
        Assertions.Check(pack.Count == 2 && pack[0].Own == null && pack[0].Shared?.EndsWith("Pack A.png") == true && pack[1].Own?.EndsWith("y.jpg") == true,
            "library: a pose shows the image named like it, else its folder's");
        Assertions.Check(pack.All(entry => entry.Written == File.GetLastWriteTimeUtc(entry.Path)), "library: a pose carries its write time, the tag cache's key");
        Assertions.Check(PoseLibrary.Search(root, "Y", 10, CancellationToken.None).Select(entry => entry.Name).SequenceEqual(["y"]) &&
                         PoseLibrary.Search(root, "pack", 10, CancellationToken.None) is [{ Folder: true, Name: "Pack A" }] &&
                         PoseLibrary.Search(root, ".pose", 10, CancellationToken.None).Count == 0 &&
                         PoseLibrary.Search(root, "o", 2, CancellationToken.None).Count == 2,
            "library: a search finds folders and poses below by name, up to its limit");
        Assertions.Check(PoseLibrary.Roots([root, Path.Combine(root, "gone")], CancellationToken.None) is [{ Folder: true }, { Name: "gone", Own: null }],
            "library: a library folder that is gone stays listed");

        // A copy keeps its old write time but is made when it arrives: that counts.
        void Dated(string relative, int made, int written)
        {
            var path = Path.Combine(root, relative);
            File.SetCreationTimeUtc(path, new DateTime(made, 1, 1, 0, 0, 0, DateTimeKind.Utc));
            File.SetLastWriteTimeUtc(path, new DateTime(written, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        }
        Make(root, "Pack A/q.pose");
        Dated("Pack A/x.pose", 2020, 2020);
        Dated("Pack A/y.pose", 2021, 2024);
        Dated("Pack A/q.pose", 2025, 2019);
        var dated = PoseLibrary.List(Path.Combine(root, "Pack A"), CancellationToken.None);
        Assertions.Check(PoseLibrary.Sorted(dated, true).Select(entry => entry.Name).SequenceEqual(["q", "y", "x"]) &&
                         PoseLibrary.Sorted(dated, false).Select(entry => entry.Name).SequenceEqual(["q", "x", "y"]),
            "library: newest first goes by when a pose was made or written, whichever is later; by name otherwise");
        var mixed = PoseLibrary.Sorted(PoseLibrary.List(root, CancellationToken.None), true);
        Assertions.Check(mixed.Take(4).All(entry => entry.Folder) && !mixed[4].Folder, "library: folders come before poses in either order");
    });

    static void FolderThumbnailRule() => InTemp(root =>
    {
        var folder = Path.Combine(root, "Pack");
        string Image(string name) => Path.Combine(folder, name);
        HashSet<string> poses = new(["a", "b"], StringComparer.OrdinalIgnoreCase);
        Assertions.Check(PoseLibrary.FolderPreview(folder, [Image("a.png"), Image("cover.png"), Image("pack.jpg")], poses) == Image("pack.jpg"),
            "folder thumbnail: the image named like the folder comes first");
        Assertions.Check(PoseLibrary.FolderPreview(folder, [Image("a.png"), Image("cover.png"), Image("b.png")], poses) == Image("cover.png") &&
                         PoseLibrary.FolderPreview(folder, [Image("a.png"), Image("cover.png"), Image("back.png")], poses) == null,
            "folder thumbnail: else the only image that isn't a pose's own, so a pack keeps its cover beside its poses' thumbnails; two such images give none");
        Assertions.Check(PoseLibrary.FolderPreview(folder, [Image("a.png")], poses) == null && PoseLibrary.FolderTile(folder, [Image("a.png")], poses) == Image("a.png"),
            "folder thumbnail: a pose's own image is never its neighbours', the only one too; the folder's tile still shows it");

        // A scene's picture is its own as a pose's is: not the other scenes', nor the poses' beside them.
        Make(root, "Scenes/Night.ipscene");
        Make(root, "Scenes/Night.png");
        Make(root, "Scenes/Plain.ipscene");
        Make(root, "Scenes/Wave.pose");
        var scenes = Path.Combine(root, "Scenes");
        Assertions.Check(PoseLibrary.List(scenes, CancellationToken.None, Game.SceneRecords.Extension) is [{ Name: "Night", Own: { } own }, { Name: "Plain", Own: null, Shared: null }] &&
                         own.EndsWith("Night.png") && PoseLibrary.List(scenes, CancellationToken.None) is [{ Name: "Wave", Own: null, Shared: null }] &&
                         PoseLibrary.List(root, CancellationToken.None) is [{ Name: "Scenes", Own: { } sceneTile }] && sceneTile.EndsWith("Night.png"),
            "folder thumbnail: a scene's picture isn't its neighbours'; the folder's tile shows it");
        Directory.Delete(scenes, true);

        // As listed: a cover not named like its folder, kept once thumbnails are made beside its poses.
        Make(root, "Pack/cover.jpg");
        Make(root, "Pack/a.pose");
        Make(root, "Pack/b.pose");
        Make(root, "Pack/a.png");
        Make(root, "Pack/b.png");
        Assertions.Check(PoseLibrary.List(root, CancellationToken.None) is [{ Folder: true, Own: { } cover }] && cover.EndsWith("cover.jpg") &&
                         PoseLibrary.List(folder, CancellationToken.None) is [{ Own: { } a, Shared: { } shared }, { Own: { } b }] &&
                         a.EndsWith("a.png") && b.EndsWith("b.png") && shared.EndsWith("cover.jpg"),
            "folder thumbnail: a pack folder keeps its cover after its poses got thumbnails, and each pose shows its own");

        // The tile falls back to the first pose's image by name; the poses' shared picture keeps the rule.
        Assertions.Check(PoseLibrary.FolderTile(folder, [Image("b.png"), Image("a.png")], poses) == Image("a.png") &&
                         PoseLibrary.FolderTile(folder, [Image("a.png"), Image("cover.png"), Image("pack.jpg")], poses) == Image("pack.jpg") &&
                         PoseLibrary.FolderTile(folder, [Image("cover.png"), Image("back.png")], poses) == null,
            "folder tile: with no picture of its own, the first pose's image by name; its own first; none without a pose's image");
        var made = Path.Combine(root, "Made");
        Make(root, "Made/A.pose");
        Make(root, "Made/B.pose");
        Make(root, "Made/C.pose");
        Make(root, "Made/B.png");
        Make(root, "Made/A.png");
        Assertions.Check(PoseLibrary.List(root, CancellationToken.None) is [{ Folder: true, Name: "Made", Own: { } tile }, _] && tile.EndsWith("A.png") &&
                         PoseLibrary.List(made, CancellationToken.None) is [{ Own: { } first }, { Own: { } second }, { Own: null, Shared: null }] &&
                         first.EndsWith("A.png") && second.EndsWith("B.png") &&
                         PoseLibrary.Roots([made], CancellationToken.None) is [{ Own: { } root1 }] && root1.EndsWith("A.png"),
            "folder tile: a folder whose thumbnails were made for some poses shows the first of them, as a library folder too; " +
            "the pose without one shows none");
    });

    static void RecycleBinRefusesGone()
    {
        // Moving a real file would leave it in your Recycle Bin, so only the refusal is checked here.
        var gone = RecycleBin.MoveAsync(Path.Combine(Path.GetTempPath(), "InstantPoseLibrary-" + Guid.NewGuid().ToString("N"), "gone.pose"));
        Assertions.Check(((IAsyncResult)gone).AsyncWaitHandle.WaitOne(5000) && gone.Exception?.InnerException is FileNotFoundException,
            "library: a pose that is gone can't be moved to the Recycle Bin, and says so");
        Exception? folder = null;
        try { RecycleBin.MoveFolder(Path.Combine(Path.GetTempPath(), "InstantPoseLibrary-" + Guid.NewGuid().ToString("N"))); }
        catch (Exception error) { folder = error; }
        Assertions.Check(folder is DirectoryNotFoundException, "library: a folder that is gone can't be moved to the Recycle Bin, and says so");
    }

    static void EmbeddedImages() =>
        Assertions.Check(PoseLibrary.EmbeddedImage(Json("""{"Base64Image":"AQID","Bones":{}}""", bom: true)) is [1, 2, 3] &&
                         PoseLibrary.EmbeddedImage(Json("""{"Base64Image":""}""")) == null &&
                         PoseLibrary.EmbeddedImage(Json("""{"Base64Image":"not base64!"}""")) == null &&
                         PoseLibrary.EmbeddedImage(Json("not a pose")) == null,
            "library: a pose file's own picture is read, and none is found in one without");

    static void EmbeddedImagesUnreadable() => InTemp(root =>
    {
        // Text no string can hold: half a surrogate pair, and a byte that isn't UTF-8.
        byte[] surrogate = Json("{\"Base64Image\":\"\\ud800\",\"Bones\":{}}");
        byte[] notUtf8 = [.. Json("{\"Base64Image\":\"AQ"), 0xFF, .. Json("ID\",\"Bones\":{}}")];
        byte[]? Read(byte[] pose)
        {
            try { return PoseLibrary.EmbeddedImage(pose); }
            catch (InvalidOperationException) { return [0]; }
        }
        Assertions.Check(Read(surrogate) == null, "library: a picture whose text is half a surrogate pair reads as none");
        Assertions.Check(Read(notUtf8) == null, "library: a picture whose text isn't UTF-8 reads as none");
        var good = Make(root, "a.pose");
        var bad = Path.Combine(root, "b.pose");
        File.WriteAllBytes(bad, surrogate);
        Assertions.Check(PoseThumbnailPlan.Missing([root], false, _ => false, CancellationToken.None).SequenceEqual([good, bad]),
            "library: one such pose doesn't stop the count of poses without a thumbnail");
    });

    static void ImagesOfAFile() => InTemp(root =>
    {
        string[] Of(string relative) => [.. PoseLibrary.ImagesOf(Path.GetFullPath(Path.Combine(root, relative))).Select(image => Path.GetFileName(image)!).Order(StringComparer.Ordinal)];
        Make(root, "Pack/a.pose");
        Make(root, "Pack/a.png");
        Make(root, "Pack/A.JPG");
        Make(root, "Pack/a.v2.pose");
        Make(root, "Pack/a.v2.jpeg");
        Make(root, "Pack/ab.png");
        Make(root, "Pack/cover.png");
        Make(root, "Pack/bare.pose");
        Assertions.Check(Of("Pack/a.pose").SequenceEqual(["A.JPG", "a.png"]) && Of("Pack/a.v2.pose").SequenceEqual(["a.v2.jpeg"]) && Of("Pack/bare.pose").Length == 0,
            $"library: every image named like a pose goes with it, no other pose's and not the cover ({string.Join(", ", Of("Pack/a.pose"))})");
        File.Delete(Path.Combine(root, "Pack", "a.pose"));
        Assertions.Check(Of("Pack/a.pose").Length == 2, "library: a pose already in the Recycle Bin still names its images");
        Make(root, "Both/s.pose");
        Make(root, "Both/s.ipscene");
        Make(root, "Both/s.png");
        Assertions.Check(Of("Both/s.pose").Length == 0 && Of("Both/s.ipscene").Length == 0, "library: an image a pose and a scene of the same name share goes with neither");
        File.Delete(Path.Combine(root, "Both", "s.pose"));
        Assertions.Check(Of("Both/s.ipscene").SequenceEqual(["s.png"]), "library: once the pose is gone, the image goes with the scene");
        Make(root, "Solo/solo.pose");
        Make(root, "Solo/Solo.png");
        Assertions.Check(Of("Solo/solo.pose").Length == 0, "library: the image named like the folder stays, the folder's picture");
        Assertions.Check(Of("gone/x.pose").Length == 0, "library: a folder that is gone gives none");
    });

    // ---- Picture sizes ----

    static byte[] PngHeader(uint width, uint height)
    {
        var bytes = new byte[33];
        new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13 }.CopyTo(bytes, 0);
        "IHDR"u8.CopyTo(bytes.AsSpan(12));
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(16), width);
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(20), height);
        return bytes;
    }

    /// <summary>A JPEG up to its frame header, <paramref name="between"/> after the start of image.</summary>
    static byte[] JpegHeader(ushort width, ushort height, byte frame = 0xC0, params byte[] between) =>
        [0xFF, 0xD8, .. between, 0xFF, frame, 0, 17, 8, (byte)(height >> 8), (byte)height, (byte)(width >> 8), (byte)width, 3, 1, 0x22, 0, 2, 0x11, 1, 3, 0x11, 1];

    static void ImageSizes()
    {
        Assertions.Check(ImageHeader.Size(PngHeader(16384, 300)) == (16384u, 300u) && ImageHeader.Size(PngHeader(uint.MaxValue, 1)) == (uint.MaxValue, 1u),
            "image size: a PNG's, from its first chunk");
        // An Exif segment holding a thumbnail with a frame header of its own, tables (C4 is no frame), and fill bytes before a marker.
        byte[] exif = [0xFF, 0xE1, 0, 23, .. JpegHeader(16, 8)];
        Assertions.Check(ImageHeader.Size(JpegHeader(640, 480)) == (640u, 480u) && ImageHeader.Size(JpegHeader(9000, 480, 0xC2)) == (9000u, 480u) &&
                         ImageHeader.Size(JpegHeader(640, 480, 0xC0, [.. exif, 0xFF, 0xC4, 0, 4, 1, 2, 0xFF, 0xFF])) == (640u, 480u),
            "image size: a JPEG's, baseline or progressive, past its other segments and the thumbnail inside one");
        var png = PngHeader(10, 10);
        var jpeg = JpegHeader(640, 480, 0xC0, exif);
        Assertions.Check(Enumerable.Range(0, 24).All(length => ImageHeader.Size(png.AsSpan(0, length)) == null) &&
                         Enumerable.Range(0, jpeg.Length - 10).All(length => ImageHeader.Size(jpeg.AsSpan(0, length)) == null),
            "image size: a header cut short anywhere gives none");
        Assertions.Check(ImageHeader.Size([0xFF, 0xD8, 0xFF, 0xE0, 0, 0, 0xFF, 0xC0, 0, 17, 8, 1, 1, 1, 1]) == null &&
                         ImageHeader.Size([0xFF, 0xD8, 0xFF, 0xDA, 0, 2, 0xFF, 0xC0, 0, 17, 8, 1, 1, 1, 1]) == null &&
                         ImageHeader.Size("GIF89a\x10\x00\x10\x00"u8) == null && ImageHeader.Size([]) == null,
            "image size: a segment of no length, a scan before any frame, another format or no bytes give none");
    }

    static void ImagesTooLarge() =>
        Assertions.Check(ImageHeader.TooLarge(PngHeader(16384, 16384)) && ImageHeader.TooLarge(PngHeader(1, 8193)) && ImageHeader.TooLarge(JpegHeader(8193, 1)) &&
                         !ImageHeader.TooLarge(PngHeader(8192, 8192)) && !ImageHeader.TooLarge(JpegHeader(8192, 8192)) && !ImageHeader.TooLarge("BM"u8),
            "image size: over 8192 pixels a side is too large; 8192 and a size that can't be read aren't");

    // ---- Favourites ----

    static void FavouritesByRelativePath()
    {
        var a = Path.Combine(Path.GetTempPath(), "LibraryA");
        var b = Path.Combine(Path.GetTempPath(), "Moved", "LibraryB");
        var favourites = new HashSet<string>(StringComparer.Ordinal);
        var pose = Path.Combine(a, "Pack", "wave.pose");
        Assertions.Check(PoseFavourites.Key([a], pose) == "Pack/wave.pose" && PoseFavourites.Key([a], a) == null &&
                         PoseFavourites.Key([a], Path.Combine(Path.GetTempPath(), "LibraryAB", "x.pose")) == null,
            "favourites: a pose's key is its path relative to its library folder, with forward slashes; a folder's own path or a look-alike folder has none");
        Assertions.Check(PoseFavourites.Set(favourites, [a], pose) == true && favourites.SetEquals(["Pack/wave.pose"]),
            "favourites: the heart keeps the relative key");
        Assertions.Check(PoseFavourites.Is(favourites, [b], Path.Combine(b, "Pack", "wave.pose")) && !PoseFavourites.Is(favourites, [b], Path.Combine(b, "wave.pose")),
            "favourites: the same pose in the library moved elsewhere is still a favourite; another path isn't");
        var nested = Path.Combine(a, "Pack");
        Assertions.Check(PoseFavourites.Key([a, nested], pose) == "wave.pose", "favourites: in nested library folders the deepest one keys it");
        Assertions.Check(PoseFavourites.Set(favourites, [a], pose) == false && favourites.Count == 0 &&
                         PoseFavourites.Set(favourites, [a], pose, false) == false && favourites.Count == 0 &&
                         PoseFavourites.Set(favourites, [a], Path.Combine(b, "x.pose")) == null,
            "favourites: a second heart takes it out, an explicit off stays off, a pose outside the library can't be one");
    }

    // ---- Pinned folders ----

    static void PinnedFoldersSorted()
    {
        PoseLibraryEntry Entry(string name, bool folder, int year) =>
            new(Path.Combine(Path.GetTempPath(), "LibraryA", name), name, folder, null, null, new DateTime(year, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        PoseLibraryEntry[] entries = [Entry("Solo", true, 2024), Entry("b", false, 2018), Entry("_Freia", true, 2019), Entry("Alpha", true, 2020),
            Entry("a", false, 2025), Entry("Zed", true, 2022)];
        // The pose "b" is "pinned" too: only folders move.
        var pins = new HashSet<string>(["_Freia", "Zed", "b"], StringComparer.Ordinal);
        bool Pinned(PoseLibraryEntry entry) => pins.Contains(entry.Name);
        string[] Names(bool newest, Func<PoseLibraryEntry, bool>? pinned) => [.. PoseLibrary.Sorted(entries, newest, pinned).Select(entry => entry.Name)];
        Assertions.Check(Names(false, null).SequenceEqual(["Alpha", "Solo", "Zed", "_Freia", "a", "b"]),
            "pinned folders: without pins the order is as before, _ after the letters");
        Assertions.Check(Names(false, Pinned).SequenceEqual(["Zed", "_Freia", "Alpha", "Solo", "a", "b"]),
            "pinned folders: by name, the pinned folders come first, then the other folders, then the poses as before");
        Assertions.Check(Names(true, Pinned).SequenceEqual(["Zed", "_Freia", "Solo", "Alpha", "a", "b"]),
            "pinned folders: newest first, the pinned folders come first, each group newest first, then the poses as before");
    }

    static void PinsBySavedKey() => InTemp(temp =>
    {
        var library = Path.Combine(temp, "Library");
        var autoSaves = Path.Combine(temp, "AutoSaves");
        var other = Path.Combine(temp, "Other");
        var pins = new HashSet<string>(StringComparer.Ordinal);
        var saves = 0;
        var state = new PoseLibraryState([library], new HashSet<string>(StringComparer.Ordinal), pins, () => saves++, autoSaves);
        var freia = Path.Combine(library, "Solo", "_Freia");
        Assertions.Check(state.CanPin(freia) && state.SetPinned(freia) == true && pins.SetEquals(["Solo/_Freia"]) && saves == 1 && state.IsPinned(freia),
            "pinned folders: a pin is keyed by the folder's path relative to its library folder, with forward slashes, and saved");
        // The Bridge tool's folders: one inside the saved one, one elsewhere.
        state.AddRoot(Path.Combine(library, "Solo"), persist: false);
        state.AddRoot(other, persist: false);
        Assertions.Check(state.IsPinned(freia) && !state.IsPinned(Path.Combine(library, "Solo")),
            "pinned folders: a pin is read against the saved folder, not the Bridge tool's folder inside it");
        Assertions.Check(state.SetPinned(library) == null && state.SetPinned(autoSaves) == null &&
                         state.SetPinned(Path.Combine(autoSaves, "2026-01-01-00-00-00")) == null && state.SetPinned(Path.Combine(other, "Sub")) == null &&
                         !state.CanPin(library) && !state.CanPin(Path.Combine(other, "Sub")) && pins.Count == 1 && saves == 1,
            "pinned folders: a library folder itself, the autosaves and a folder only under the Bridge tool's can't be pinned, and nothing is saved");
        Assertions.Check(state.SetPinned(freia) == false && pins.Count == 0 && saves == 2 && !state.IsPinned(freia) &&
                         state.SetPinned(freia, false) == false && pins.Count == 0,
            "pinned folders: a second pin unpins it, saved; an explicit off stays off");
    });

    static void FavouritesAndTagsInSearch() => InTemp(root =>
    {
        var wave = Make(root, "Pack/wave.pose", PoseText());
        Make(root, "Pack/sit.pose", PoseText());
        var lie = Make(root, "Other/lie.pose", PoseText());
        var favourites = new HashSet<string>(StringComparer.Ordinal) { "Pack/wave.pose", "Other/lie.pose" };
        bool Keep(string path) => PoseFavourites.Is(favourites, [root], path);
        var found = PoseLibrary.Search(root, string.Empty, 50, CancellationToken.None, Keep);
        Assertions.Check(found.Select(entry => entry.Path).Order().SequenceEqual(new[] { lie, wave }.Order()) && found.All(entry => !entry.Folder),
            "favourites: the filter finds the favourite poses in and below the folder, and no folders");
        Assertions.Check(PoseLibrary.Search(root, "wa", 50, CancellationToken.None, Keep) is [{ Name: "wave" }],
            "favourites: with a text, only the favourites whose names hold it");
        var tagged = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { lie };
        Assertions.Check(PoseLibrary.Search(root, "relaxed", 50, CancellationToken.None, tagged: tagged) is [{ Name: "lie" }],
            "tags: a search finds a pose whose tags, read, hold the text, whatever its name");
    });

    // ---- Tags ----

    static void TagCacheByWriteTime() => InTemp(root =>
    {
        var path = Make(root, "a.pose", PoseText("Sitting", "outdoor"));
        var first = new DateTime(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var second = new DateTime(2025, 6, 1, 0, 0, 0, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(path, first);
        var cache = new PoseTagCache();
        Assertions.Check(cache.Get(path, first) == null, "tags: nothing is known before a tile asks");
        var reading = cache.Request(path, first);
        reading?.Wait(5000);
        Assertions.Check(reading != null && cache.Get(path, first) is { } tags && tags.SequenceEqual(["Sitting", "outdoor"]),
            "tags: a tile's request reads the file's tags on a task");
        Assertions.Check(cache.Request(path, first) == null, "tags: tags read for that write time aren't read again");
        Assertions.Check(cache.Matching("SIT").Contains(path) && cache.Matching("indoor").Count == 0 && cache.Matching("").Count == 0,
            "tags: the search matches tags read, in any case");

        File.WriteAllText(path, PoseText("Standing"));
        File.SetLastWriteTimeUtc(path, second);
        Assertions.Check(cache.Get(path, second) == null, "tags: a file written since isn't taken from the cache");
        cache.Request(path, second)?.Wait(5000);
        Assertions.Check(cache.Get(path, second) is { } again && again.SequenceEqual(["Standing"]) && cache.Get(path, first) == null &&
                         !cache.Matching("sitting").Contains(path),
            "tags: the new write time reads the new tags, and the old ones go");
    });

    static void TagsRead()
    {
        Assertions.Check(PoseFiles.ReadTags(Json("""{"Tags":["a",{"Name":"b"},"",3],"Bones":{}}""", bom: true)).SequenceEqual(["a", "b"]) &&
                         PoseFiles.ReadTags(Json("""{"Bones":{}}""")).Length == 0 && PoseFiles.ReadTags(Json("not json")).Length == 0,
            "tags: read alone from texts or Brio's named objects; none from a file without or from bytes that aren't JSON");
        byte[] broken = [.. Encoding.UTF8.GetBytes("{\"Tags\":[\"a"), 0xFF, .. Encoding.UTF8.GetBytes("\"],\"Bones\":{}}")];
        Assertions.Check(PoseFiles.ReadTags(broken).Length == 0, "tags: a tag that isn't UTF-8 reads as none, without throwing");
        InTemp(root =>
        {
            var cache = new PoseTagCache();
            var written = new DateTime(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            var bad = Enumerable.Range(0, 6).Select(i =>
            {
                var path = Path.Combine(root, $"bad{i}.pose");
                File.WriteAllBytes(path, broken);
                return path;
            }).ToArray();
            foreach (var path in bad)
                cache.Request(path, written)?.Wait(5000);
            var good = Make(root, "good.pose", PoseText("fine"));
            cache.Request(good, written)?.Wait(5000);
            Assertions.Check(bad.All(path => cache.Get(path, written) is { Length: 0 }) && cache.Get(good, written) is ["fine"],
                "tags: files whose tags can't be read count as read without tags, and never stop the next ones");
        });
    }

    // ---- Edit details ----

    static void DetailsKeepTheBones()
    {
        // Anamnesis's names, a legacy root, a field no reader here knows, comments and a trailing comma: all must stay as they are.
        var original = Json("""
            {
              // Written by hand.
              "FileExtension": ".pose",
              "TypeName": "Anamnesis Pose",
              "Author": "Old",
              "Tags": ["old"],
              "Position": "1.5, 0, -2.25",
              "Rotation": "0, 0.70710677, 0, 0.70710677",
              "Scale": "1, 1, 1",
              "CustomThing": { "Kept": [1, 2, 3] },
              "Bones": {
                "Waist": { "Position": "0, 1.0500000, 0.01", "Rotation": "0.1, 0.2, 0.3, 0.9", "Scale": "1, 1, 1" },
                "j_kosi": { "Position": "0, 1, 0", "Rotation": "0, 0, 0, 1" },
                "far": { "Position": "5000, 0, 0", "Rotation": "0, 0, 0, 1" },
              },
            }
            """, bom: true);
        var image = Convert.ToBase64String([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1]);
        var written = PoseFiles.WithMetadata(original, new PoseMetadata("  Luci  ", "2", "A wave", ["standing", "wave"], image));
        var options = new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip };
        using var before = JsonDocument.Parse(original.AsMemory(3), options);
        using var after = JsonDocument.Parse(written);
        var was = before.RootElement;
        var now = after.RootElement;
        Assertions.Check(JsonElement.DeepEquals(was.GetProperty("Bones"), now.GetProperty("Bones")),
            "edit details: the bones stay exactly as written, Anamnesis's names and the bone no reader takes included");
        Assertions.Check(JsonElement.DeepEquals(was.GetProperty("CustomThing"), now.GetProperty("CustomThing")) &&
                         now.GetProperty("Position").GetString() == "1.5, 0, -2.25" && now.GetProperty("TypeName").GetString() == "Anamnesis Pose" &&
                         !now.TryGetProperty("FileVersion", out _),
            "edit details: the legacy root, the type and another tool's field stay; nothing is added but the details");
        Assertions.Check(now.GetProperty("Author").GetString() == "Luci" && now.GetProperty("Version").GetString() == "2" &&
                         now.GetProperty("Description").GetString() == "A wave" && now.GetProperty("Base64Image").GetString() == image &&
                         now.GetProperty("Tags").EnumerateArray().Select(tag => tag.GetString()).SequenceEqual(["standing", "wave"]),
            "edit details: the details are written, trimmed as an export writes them");
        var read = PoseFiles.Parse(written);
        var old = PoseFiles.Parse(original);
        Assertions.Check(read.Bones.Count == old.Bones.Count && old.Bones.All(bone => read.Bones[bone.Key] == bone.Value) && read.Position == old.Position,
            "edit details: the pose reads back the same, bone for bone");

        var cleared = PoseFiles.WithMetadata(written, new PoseMetadata(" ", null, "", [], null));
        using var blank = JsonDocument.Parse(cleared);
        Assertions.Check(!blank.RootElement.TryGetProperty("Author", out _) && !blank.RootElement.TryGetProperty("Tags", out _) &&
                         !blank.RootElement.TryGetProperty("Base64Image", out _) && !blank.RootElement.TryGetProperty("Description", out _) &&
                         JsonElement.DeepEquals(blank.RootElement.GetProperty("Bones"), was.GetProperty("Bones")),
            "edit details: blank details are taken out, as an export leaves them out");
        Assertions.Reject(() => PoseFiles.WithMetadata(Json("""{"Author":"x"}"""), new PoseMetadata("y", null, null, [], null)),
            "edit details: a file without bones isn't rewritten");
        var twice = Json("""{"Author":"a","Author":"b","Bones":{"j_kosi":{"Position":"0, 1, 0","Rotation":"0, 0, 0, 1"}}}""");
        try
        {
            PoseFiles.WithMetadata(twice, new PoseMetadata("y", null, null, [], null));
            Assertions.Fail("edit details: a field written twice is refused as not safe to rewrite (it was rewritten)");
        }
        catch (Exception e)
        {
            Assertions.Check(e is InvalidDataException && e.Message.Contains("twice"),
                $"edit details: a field written twice is refused as not safe to rewrite ({e.GetType().Name}: {e.Message})");
        }
    }

    // ---- Autosave ----

    static void AutoSaveDueOnChange()
    {
        BoneEdit Edit(int actor, string bone, float x) => new(new BoneKey(actor, SkeletonSlot.Body, 0, bone), new BoneOffset(new Vector3(x, 0, 0), Quaternion.Identity, Vector3.Zero));
        var marks = new AutoSaveMarks();
        Assertions.Check(!marks.Due(201, [], null), "autosave: an actor without edits isn't saved");
        BoneEdit[] edits = [Edit(201, "j_kosi", .1f), Edit(201, "j_kubi", .2f)];
        Assertions.Check(marks.Due(201, edits, null), "autosave: an edited actor never saved is due");
        marks.Saved(201, edits, null);
        Assertions.Check(!marks.Due(201, [Edit(201, "j_kosi", .1f), Edit(201, "j_kubi", .2f)], null), "autosave: the same edits since the last autosave aren't saved again");
        Assertions.Check(marks.Due(201, [Edit(201, "j_kosi", .1f), Edit(201, "j_kubi", .25f)], null) && marks.Due(201, [Edit(201, "j_kosi", .1f)], null),
            "autosave: an edit changed or dropped since makes it due");
        var moved = new ModelPose(new ActorTransform(Vector3.Zero, Quaternion.Identity, Vector3.One), new ActorTransform(Vector3.UnitX, Quaternion.Identity, Vector3.One));
        Assertions.Check(marks.Due(201, edits, moved) && marks.Due(202, [], moved), "autosave: a model transform set counts as an edit and a change");
        marks.Saved(202, [], moved);
        marks.Keep([202]);
        Assertions.Check(marks.Due(201, edits, null) && !marks.Due(202, [], moved), "autosave: an actor gone is forgotten; one still there keeps its mark");
    }

    static void AutoSaveFileNames()
    {
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string[] names = [PoseAutoSaves.FileName("Aya Brea", used), PoseAutoSaves.FileName("a/b:c*?\"<>|", used), PoseAutoSaves.FileName("CON", used),
            PoseAutoSaves.FileName("  ", used), PoseAutoSaves.FileName("Name.", used), PoseAutoSaves.FileName("aya brea", used),
            PoseAutoSaves.FileName("Aya Brea", used), PoseAutoSaves.FileName(new string('x', 200), used)];
        Assertions.Check(names[0] == "Aya Brea" && names[1] == "a_b_c______" && names[2] == "_CON" && names[3] == "Actor" && names[4] == "Name",
            "autosave: an actor's name is made safe: bad characters, a name Windows keeps, none, a trailing dot");
        Assertions.Check(names[5] == "aya brea (2)" && names[6] == "Aya Brea (3)", "autosave: two actors of the same name (in any case) get their own files");
        Assertions.Check(names[7].Length == 64 && names.All(name => PoseFiles.NameProblem(name) == null), "autosave: every name is one a pose file can have");
    }

    static void AutoSavePruning()
    {
        var names = new[] { "2026-01-01-10-00-00", "2026-01-01-09-00-00", "2026-02-01-00-00-00", "My poses", "2026-13-01-00-00-00", "2025-12-31-23-59-59" };
        Assertions.Check(PoseAutoSaves.Pruned(names, 2).SequenceEqual(["2026-01-01-09-00-00", "2025-12-31-23-59-59"]),
            "autosave: pruning picks the oldest autosave folders past the newest N, and never another folder");
        Assertions.Check(PoseAutoSaves.FolderName(new DateTime(2026, 12, 1, 9, 5, 7)) == "2026-12-01-09-05-07" && PoseAutoSaves.IsFolderName("2026-12-01-09-05-07"),
            "autosave: a folder is named for its time and read back as one");

        InTemp(root =>
        {
            foreach (var name in names)
            {
                Make(root, Path.Combine(name, "x.pose"));
                if (PoseAutoSaves.IsFolderName(name))
                    Directory.SetCreationTimeUtc(Path.Combine(root, name), DateTime.ParseExact(name, PoseAutoSaves.FolderFormat, System.Globalization.CultureInfo.InvariantCulture));
            }
            var file = new PoseFile("Instant", ImmutableDictionary<string, MotionTransform>.Empty.Add("j_kosi", MotionTransform.Identity));
            var written = PoseAutoSaves.Write(root, new DateTime(2026, 3, 1, 12, 0, 0), [("Aya", file), ("Aya (2)", file)], 3, Delete);
            var left = Directory.EnumerateDirectories(root).Select(path => Path.GetFileName(path)).Order(StringComparer.Ordinal).ToArray();
            Assertions.Check(left.SequenceEqual(["2026-01-01-10-00-00", "2026-02-01-00-00-00", "2026-03-01-12-00-00", "2026-13-01-00-00-00", "My poses"]),
                "autosave: a write keeps the newest N autosave folders, its own included, and leaves other folders alone");
            Assertions.Check(Path.GetFileName(written) == "2026-03-01-12-00-00" &&
                             PoseAutoSaves.List(root) is [{ Poses: ["Aya (2).pose", "Aya.pose"] }, ..] &&
                             PoseFiles.Parse(File.ReadAllBytes(Path.Combine(written, "Aya.pose"))).Bones.ContainsKey("j_kosi"),
                "autosave: each actor's pose is written whole in the new folder, which lists first");
            PoseAutoSaves.Write(root, new DateTime(2026, 3, 1, 12, 0, 1), [("Aya", file)], null, Delete);
            Assertions.Check(Directory.EnumerateDirectories(root).Count() == 6, "autosave: a write without a count (the Bridge tool's) prunes nothing");
            var again = PoseAutoSaves.Write(root, new DateTime(2026, 3, 1, 12, 0, 1), [("Aya", file)], null, Delete);
            Assertions.Check(Path.GetFileName(again) == "2026-03-01-12-00-02", "autosave: two in one second (two game clients) get a folder each");
        });
        InTemp(root =>
        {
            var file = new PoseFile("Instant", ImmutableDictionary<string, MotionTransform>.Empty.Add("j_kosi", MotionTransform.Identity));
            foreach (var minute in new[] { 57, 58, 59 })
                Dated(PoseAutoSaves.Write(root, new DateTime(2026, 10, 25, 2, minute, 0), [("Aya", file)], null, Delete), minute);
            // Summer time ended: the clock is back at 2:00.
            var kept = Path.GetFileName(PoseAutoSaves.Write(root, new DateTime(2026, 10, 25, 2, 0, 0), [("Aya", file)], 2, Delete));
            Assertions.Check(Directory.EnumerateDirectories(root).Select(path => Path.GetFileName(path)).Order(StringComparer.Ordinal).SequenceEqual([kept, "2026-10-25-02-59-00"]),
                "autosave: with the clock gone back the newest is still the one just written, not the latest name");
            for (var n = 0; n < 3; n++)
                Directory.CreateDirectory(Path.Combine(root, $"2026-10-26-10-00-0{n}"));
            Assertions.Check(PoseAutoSaves.Prune(root, 2, Delete) == 1 && Directory.EnumerateDirectories(root).Count(path => Directory.EnumerateFiles(path, "*.pose").Any()) == 2,
                "autosave: folders without poses are counted by themselves and push no pose out");
            static void Dated(string folder, int minute) => Directory.SetCreationTimeUtc(folder, new DateTime(2026, 10, 25, 0, minute, 0, DateTimeKind.Utc));
        });
    }

    static void AutoSaveKeepAndTestFolder()
    {
        Assertions.Check(PoseAutoSaves.ClampKeep(0) == 1 && PoseAutoSaves.ClampKeep(-5) == 1 && PoseAutoSaves.ClampKeep(5000) == PoseAutoSaves.MaxKeep &&
                         PoseAutoSaves.ClampKeep(60) == 60 && PoseAutoSaves.ClampSeconds(0) == PoseAutoSaves.MinSeconds,
            "autosave: the kept count a prune reads is the saved one, at least one, so a prune never empties the folder");
        InTemp(temp =>
        {
            var root = Path.Combine(temp, "AutoSaves");
            var test = PoseAutoSaves.TestRoot(root + Path.DirectorySeparatorChar);
            Assertions.Check(test == Path.Combine(temp, "AutoSaves-Test") && !test.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase),
                "autosave: the Bridge tool's test folder sits beside the real one, never in it");
            var file = new PoseFile("Instant", ImmutableDictionary<string, MotionTransform>.Empty.Add("j_kosi", MotionTransform.Identity));
            PoseAutoSaves.Write(root, new DateTime(2026, 1, 1, 0, 0, 0), [("Aya", file)], PoseAutoSaves.ClampKeep(0), Delete);
            PoseAutoSaves.Write(root, new DateTime(2026, 1, 2, 0, 0, 0), [("Aya", file)], PoseAutoSaves.ClampKeep(0), Delete);
            PoseAutoSaves.Write(test, new DateTime(2026, 1, 3, 0, 0, 0), [("Aya", file)], null, Delete);
            Assertions.Check(PoseAutoSaves.List(root) is [{ Folder: var kept }] && kept.EndsWith("2026-01-02-00-00-00") &&
                             PoseAutoSaves.List(test).Count == 1,
                "autosave: a keep of nothing still keeps the newest; a test save lands in the test folder and leaves the real one as it was");
        });
    }

    static void AutoSaveWhileDriven() => InTemp(temp =>
    {
        var root = Path.Combine(temp, "AutoSaves");
        var file = new PoseFile("Instant", ImmutableDictionary<string, MotionTransform>.Empty.Add("j_kosi", MotionTransform.Identity));
        bool held = false, driven = true;
        Exception? broken = null;
        var failures = 0;
        var testing = new AutoSaveTesting(() => held, () => broken != null ? throw broken : driven, _ => failures++);
        var discarded = new List<string>();
        var second = 0;
        // Timed autosaves take the test's word for the folder too; Save now only for the prune.
        string Save(bool now = false)
        {
            var (folder, keep) = PoseAutoSaves.Target(root, 2, !now && testing.Read(), testing.Read());
            return PoseAutoSaves.Write(folder, new DateTime(2026, 12, 22, 17, 31, second++), [("Aya", file)], keep, path =>
            {
                discarded.Add(Path.GetFileName(path));
                Delete(path);
            });
        }
        string[] Own() => [.. PoseAutoSaves.List(root).Select(save => Path.GetFileName(save.Folder))];
        foreach (var name in new[] { "2026-01-01-00-00-00", "2026-01-02-00-00-00" })
        {
            Make(root, Path.Combine(name, "x.pose"));
            Directory.SetCreationTimeUtc(Path.Combine(root, name), DateTime.ParseExact(name, PoseAutoSaves.FolderFormat, System.Globalization.CultureInfo.InvariantCulture));
        }

        var written = new[] { Save(), Save(), Save() };
        Assertions.Check(written.All(path => Path.GetDirectoryName(path) == PoseAutoSaves.TestRoot(root)) && discarded.Count == 0 &&
                         Own().SequenceEqual(["2026-01-02-00-00-00", "2026-01-01-00-00-00"]) && PoseAutoSaves.List(PoseAutoSaves.TestRoot(root)).Count == 3,
            "autosave: with the settings not held but XIV Bridge driving, it goes to the test folder and prunes nothing, there or in yours");
        testing.Ended();
        (held, driven) = (true, false);
        Assertions.Check(testing.Read(), "autosave: the settings held are a test, whatever XIV Bridge says");
        testing.Ended();
        held = false;
        Assertions.Check(Path.GetDirectoryName(Save()) == root && discarded.SequenceEqual(["2026-01-01-00-00-00"]) &&
                         Own().SequenceEqual(["2026-12-22-17-31-03", "2026-01-02-00-00-00"]),
            "autosave: not held and not driven, it goes to your folder and the oldest past the kept count goes");
        broken = new InvalidOperationException("no such gate");
        Assertions.Check(!testing.Read() && !testing.Read() && failures == 1 && Path.GetDirectoryName(Save()) == root,
            "autosave: a XIV Bridge that can't be asked counts as not driving, said once");
        held = true;
        Assertions.Check(testing.Read(), "autosave: the settings held are a test with XIV Bridge's IPC broken too");
        var (own, gone) = (Own(), discarded.Count);
        var saved = Save(now: true);
        Assertions.Check(Path.GetDirectoryName(saved) == root && discarded.Count == gone && Own().Length == own.Length + 1 && own.All(Own().Contains),
            "autosave: Save now in a test's GPose visit still goes to your folder, and prunes nothing");
        testing.Ended();
        held = false;
        Save(now: true);
        Assertions.Check(Own().Length == 2, "autosave: Save now in a visit of your own prunes to the kept count");
    });

    static void AutoSaveAfterTheHoldLapsed()
    {
        bool held = false, driven = true;
        var asked = 0;
        var testing = new AutoSaveTesting(() => held, () =>
        {
            asked++;
            return driven;
        }, _ => { });
        testing.Watch(0);
        driven = false;
        Assertions.Check(testing.Read() && testing.Read(), "autosave: a test seen as GPose starts keeps the visit's autosaves in the test folder after its hold lapses");
        testing.Ended();
        Assertions.Check(!testing.Read(), "autosave: the next GPose visit, with no test, is yours again");

        testing.Ended();
        asked = 0;
        for (var now = 0L; now < 2 * AutoSaveTesting.CheckMilliseconds; now += 16)
            testing.Watch(now);
        Assertions.Check(asked == 2, "autosave: XIV Bridge is asked every few seconds, not every frame");
        driven = true;
        testing.Watch(3 * AutoSaveTesting.CheckMilliseconds);
        driven = false;
        Assertions.Check(testing.Read(), "autosave: a test that came and went between two autosaves still counts");

        testing.Ended();
        held = true;
        testing.Watch(0);
        held = false;
        Assertions.Check(testing.Read(), "autosave: the settings released mid-visit keep it a test's too");
    }

    static void AutoSaveRecycles() => InTemp(temp =>
    {
        var root = Path.Combine(temp, "AutoSaves");
        var bin = Directory.CreateDirectory(Path.Combine(temp, "Bin")).FullName;
        var failures = new List<Exception>();
        string Folder(string name)
        {
            Make(root, Path.Combine(name, "a.pose"));
            Make(root, Path.Combine(name, "b.pose"));
            return Path.Combine(root, name);
        }
        void Works(string folder) => PoseAutoSaves.Discard(folder, path => Directory.Move(path, Path.Combine(bin, Path.GetFileName(path))), failures.Add);
        void Fails(string folder) => PoseAutoSaves.Discard(folder, _ => throw new IOException("no bin"), failures.Add);

        var first = Folder("2026-01-01-00-00-00");
        Folder("2026-01-02-00-00-00");
        Directory.SetCreationTimeUtc(first, new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        Assertions.Check(PoseAutoSaves.Prune(root, 1, Works) == 1 && !Directory.Exists(first) && failures.Count == 0 &&
                         Directory.EnumerateFiles(Path.Combine(bin, "2026-01-01-00-00-00")).Count() == 2,
            "autosave prune: an old autosave goes to the bin whole");
        var third = Folder("2026-01-03-00-00-00");
        Directory.SetCreationTimeUtc(third, new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        using (File.Open(Path.Combine(third, "b.pose"), FileMode.Open, FileAccess.Read, FileShare.Read))
            Assertions.Check(PoseAutoSaves.Prune(root, 1, Fails) == 0 && Directory.EnumerateFiles(third).Count() == 2 && failures.Count == 0,
                "autosave prune: one with a file in use stays whole for the next prune");
        Assertions.Check(PoseAutoSaves.Prune(root, 1, Fails) == 1 && !Directory.Exists(third) && failures is [IOException { Message: "no bin" }],
            "autosave prune: one the bin won't take is deleted, and why is said, so the kept count holds");
    });

    static void SavedKeysIgnoreBridgeFolders() => InTemp(temp =>
    {
        var library = Path.Combine(temp, "Library");
        var pack = Path.Combine(library, "Pack");
        var other = Path.Combine(temp, "Other");
        var savedRoots = new List<string> { library };
        var savedFavourites = new HashSet<string>(StringComparer.Ordinal);
        var saves = 0;
        var state = new PoseLibraryState(savedRoots, savedFavourites, [], () => saves++, Path.Combine(temp, "AutoSaves"));
        // The Bridge tool's folders: one inside the saved one, one elsewhere.
        state.AddRoot(pack, persist: false);
        state.AddRoot(other, persist: false);
        Assertions.Check(savedRoots.SequenceEqual([library]) && saves == 0 && state.Roots.Count == 3,
            "library state: folders the Bridge tool adds are kept in memory, the saved list untouched");
        var wave = Path.Combine(pack, "wave.pose");
        Assertions.Check(state.SetFavourite(wave) == true && savedFavourites.SetEquals(["Pack/wave.pose"]) && saves == 1 && state.IsFavourite(wave),
            "library state: a favourite saved is keyed against the saved folder, not the Bridge tool's folder inside it");
        var elsewhere = Path.Combine(other, "x.pose");
        Assertions.Check(state.SetFavourite(elsewhere) == true && savedFavourites.SetEquals(["Pack/wave.pose"]) && saves == 1 && state.IsFavourite(elsewhere),
            "library state: a favourite only in a Bridge tool's folder is kept in memory, never saved");
        Assertions.Check(state.IsSaved(Path.Combine(pack, "Sub")) && !state.IsSaved(other) && !state.IsSaved(Path.Combine(other, "Sub")),
            "library state: only a folder in a saved library folder may be saved as the folder shown");
        state.DropUnsaved();
        Assertions.Check(!state.IsFavourite(elsewhere) && state.IsFavourite(wave) && state.Roots.SequenceEqual([library]),
            "library state: a reset drops the Bridge tool's folders and favourites and keeps the saved ones");
        Assertions.Check(state.SetFavourite(wave, false, persist: false) == false && savedFavourites.Count == 1 && !state.IsFavourite(wave) && saves == 1,
            "library state: a change without saving leaves the saved favourites as they were");
    });

    // ---- Random pose ----

    static void RaceFolderLabels()
    {
        bool Labelled(string name, params string[] labels) => PoseRaceFolders.Labels(name).SetEquals(labels);
        Assertions.Check(Labelled("Viera", "viera") && Labelled("Au Ra Poses", "aura") && Labelled("Miqo'te F", "miqote") &&
                         Labelled("Hyur & Elezen", "hyur", "elezen") && Labelled("Highlander", "highlander"),
            "race folders: a folder name's race words label it, Au Ra and Miqo'te included");
        Assertions.Check(Labelled("Miqo\u2019te", "miqote") && Labelled("AU_RA", "aura") && Labelled("Lala-Roe pairs", "lalafell", "roegadyn") &&
                         Labelled("hroth (M)", "hrothgar"),
            "race folders: a curly apostrophe, any separator, case and short names label too");
        Assertions.Check(Labelled("Lalafells", "lalafell") && Labelled("Vieras", "viera") && Labelled("Highlanders", "highlander") &&
                         Labelled("Roes", "roegadyn") && Labelled("Miqos", "miqote") && Labelled("Elezens", "elezen") && Labelled("Helions", "hrothgar"),
            "race folders: a plural labels as its race");
        Assertions.Check(Labelled("Hrothgal", "hrothgar") && Labelled("Xaela F", "aura") && Labelled("Raen", "aura") && Labelled("Rava", "viera") &&
                         Labelled("Veena", "viera") && Labelled("Duskwight", "elezen") && Labelled("Wildwood", "elezen") &&
                         Labelled("Plainsfolk", "lalafell") && Labelled("Dunesfolk", "lalafell") && Labelled("Hellsguard", "roegadyn") &&
                         Labelled("Helion", "hrothgar") && Labelled("Keeper") && Labelled("Seeker") && Labelled("Sea Wolf") && Labelled("Lost"),
            "race folders: Hrothgal and the clans' own names label, the clans named by common words don't");
        Assertions.Check(Labelled("AuRa", "aura") && Labelled("AuRas", "aura") && Labelled("Au Ra", "aura") && Labelled("Au'Ra", "aura") &&
                         Labelled("au\u2019ra", "aura") && Labelled("Au Ras", "aura"),
            "race folders: Au Ra is two words, Au'Ra, or one word with a capital R inside, plurals too");
        Assertions.Check(Labelled("Aura Farming") && Labelled("Dark Aura") && Labelled("aura") && Labelled("AURA") && Labelled("Auras"),
            "race folders: aura alone is an English word, not Au Ra");
        Assertions.Check(Labelled("Hyur Highlander", "highlander") && Labelled("Midlander Hyur", "midlander") && Labelled("Hyur", "hyur") &&
                         !PoseRaceFolders.Fits("Hyur Highlander", PoseRaceFolders.Race(101)?.Keys) &&
                         PoseRaceFolders.Fits("Hyur Highlander", PoseRaceFolders.Race(301)?.Keys),
            "race folders: a Hyur clan named beside Hyur is for that clan alone");
        Assertions.Check(Labelled("Dance") && Labelled("Couples") && Labelled("Aurora") && Labelled("Roleplay") && Labelled("Au Revoir") && Labelled(""),
            "race folders: a folder with no race word isn't a race folder, a word only holding one included");

        bool Keys(ushort id, params string[] keys) => PoseRaceFolders.Race(id)?.Keys.SetEquals(keys) == true;
        Assertions.Check(Keys(101, "hyur", "midlander") && Keys(301, "hyur", "highlander") && Keys(801, "miqote") && Keys(1101, "lalafell") &&
                         Keys(1801, "viera") && PoseRaceFolders.Race(1301)?.Name == "Au Ra" && PoseRaceFolders.Race(401)?.Name == "Hyur",
            "race folders: a model's race comes from its RaceSexId, Hyur's with its clan");
        Assertions.Check(PoseRaceFolders.Race(0) == null && PoseRaceFolders.Race(9104) == null && PoseRaceFolders.Race(1901) == null,
            "race folders: an id outside the playable races has none");
        Assertions.Check(PoseRaceFolders.Fits("Hyur", PoseRaceFolders.Race(101)?.Keys) && PoseRaceFolders.Fits("Hyur", PoseRaceFolders.Race(301)?.Keys) &&
                         !PoseRaceFolders.Fits("Highlander", PoseRaceFolders.Race(101)?.Keys) && PoseRaceFolders.Fits("Viera", null),
            "race folders: Hyur fits both clans, Highlander only highlanders, and no race fits every folder");
    }

    static void RandomPoseRaceFolders() => InTemp(root =>
    {
        Make(root, "a.pose");
        Make(root, "Viera/v.pose");
        Make(root, "Au Ra Poses/x.pose");
        Make(root, "Highlander/h.pose");
        Make(root, "Hyur/y.pose");
        Make(root, "Dance/Viera F/vf.pose");
        Make(root, "Dance/d.pose");
        Make(root, "Dance/notes.txt");
        var hidden = Directory.CreateDirectory(Path.Combine(root, "Hidden"));
        Make(root, "Hidden/secret.pose");
        hidden.Attributes |= FileAttributes.Hidden;

        string[] For(string from, ushort? raceSexId)
        {
            var keys = raceSexId is { } id ? PoseRaceFolders.Race(id)?.Keys : null;
            return [.. PoseLibrary.AllPoses(from, name => PoseRaceFolders.Fits(name, keys), CancellationToken.None)
                .Select(Path.GetFileNameWithoutExtension).OfType<string>().Order(StringComparer.Ordinal)];
        }
        Assertions.Check(For(root, 1801).SequenceEqual(["a", "d", "v", "vf"]),
            "random pose: a Viera gets the poses outside race folders and the Viera ones, at any depth");
        Assertions.Check(For(root, 301).SequenceEqual(["a", "d", "h", "y"]) && For(root, 101).SequenceEqual(["a", "d", "y"]),
            "random pose: a highlander gets Highlander and Hyur folders, a midlander only Hyur");
        Assertions.Check(For(root, null).SequenceEqual(["a", "d", "h", "v", "vf", "x", "y"]) && For(root, 9104).SequenceEqual(For(root, null)),
            "random pose: a non-human actor, or one of no playable race, walks every folder; hidden ones and other files are left out");
        Assertions.Check(For(Path.Combine(root, "Viera"), 101).SequenceEqual(["v"]),
            "random pose: the folder shown is never filtered, only the folders below it");
        Assertions.Reject(() => PoseLibrary.AllPoses(Path.Combine(root, "gone"), _ => true, CancellationToken.None),
            "random pose: a folder that is gone fails the read");
        using (var cancelled = new CancellationTokenSource())
        {
            cancelled.Cancel();
            var stopped = false;
            try { PoseLibrary.AllPoses(root, _ => true, cancelled.Token); }
            catch (OperationCanceledException) { stopped = true; }
            Assertions.Check(stopped, "random pose: a cancelled read stops");
        }

        // The "All folders" view: the library folders themselves, by their names, and one inside another read once.
        var dance = Path.Combine(root, "Dance");
        var viera = Path.Combine(root, "Viera");
        var gone = Path.Combine(root, "gone");
        string[] roots = [root, dance, viera, gone];
        var hyur = PoseRaceFolders.Race(101)?.Keys;
        Assertions.Check(PoseRaceFolders.Roots(roots, hyur).SequenceEqual([root]) &&
                         PoseRaceFolders.Roots([dance, viera, gone], hyur).SequenceEqual([dance, gone]) &&
                         PoseRaceFolders.Roots([dance, viera], null).SequenceEqual([dance, viera]) &&
                         PoseRaceFolders.Roots([root + Path.DirectorySeparatorChar, dance], null).SequenceEqual([root + Path.DirectorySeparatorChar]),
            "random pose: all folders drops a library folder named for another race, and one inside another read");
        string[] Names(IEnumerable<string> poses) => [.. poses.Select(Path.GetFileNameWithoutExtension).OfType<string>().Order(StringComparer.Ordinal)];
        Assertions.Check(Names(PoseRaceFolders.Poses(null, [dance, viera, gone], hyur, CancellationToken.None)).SequenceEqual(["d"]) &&
                         Names(PoseRaceFolders.Poses(null, roots, hyur, CancellationToken.None)).SequenceEqual(["a", "d", "y"]) &&
                         Names(PoseRaceFolders.Poses(null, [dance, viera], PoseRaceFolders.Race(1801)?.Keys, CancellationToken.None)).SequenceEqual(["d", "v", "vf"]) &&
                         Names(PoseRaceFolders.Poses(null, roots, null, CancellationToken.None)).Length == 7,
            "random pose: all folders reads each pose once, past the race folders, a folder that is gone giving none");
        Assertions.Check(Names(PoseRaceFolders.Poses(viera, roots, hyur, CancellationToken.None)).SequenceEqual(["v"]),
            "random pose: a folder shown is read alone, never filtered");
    });
}
