using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Textures;
using Dalamud.Interface.Textures.TextureWraps;
using Dalamud.Plugin.Services;
using InstantPose.Game;
using InstantPose.Posing;

namespace InstantPose.Windows;

/// <summary>
/// The pose library's tile pictures, made small as they load: a pose pack's picture is often 4K, and a folder
/// shows dozens. A pose shows its own image, else the one its file holds, else its folder's. Pictures load two
/// at a time and only for tiles drawn; past <see cref="Kept"/>, the ones not drawn for a while are let go
/// (<see cref="TileCache{T}"/>). Copied from Instant Edit's <c>Ui/Timeline/PoseThumbnails.cs</c> (f0de8cf7).
/// </summary>
internal sealed class PoseThumbnails : IDisposable
{
    private const string DebugName = "InstantPose.PoseBrowser";
    // Sharp at the largest tile size (see Configuration.MaxPoseLibraryTile) under a raised UI scale.
    private const int Edge = 512;
    private const int Loading = 2;
    private const int Kept = 160;
    // Frames a picture stays after it was last drawn before it can be let go.
    private const int Grace = 120;
    private const long MaximumImageBytes = 64L * 1024 * 1024;

    private readonly ITextureProvider textures;
    private readonly TileCache<IDalamudTextureWrap> pictures;
    private bool disposed;

    public PoseThumbnails(ITextureProvider textures)
    {
        this.textures = textures;
        pictures = new((path, pose) => pose ? Held(path) : Read(path), Loading, Kept, Grace);
    }

    /// <summary>The picture for <paramref name="entry"/>'s tile, or null while it loads or when there is none.</summary>
    public IDalamudTextureWrap? Get(PoseLibraryEntry entry)
    {
        if (entry.Own is { } own)
            return Get(own, false);
        if (entry.Folder)
            return null;
        // While the pose file is looked into, its folder's picture shows.
        return Get(entry.Path, true) ?? (entry.Shared is { } shared ? Get(shared, false) : null);
    }

    /// <summary>Forgets <paramref name="path"/>'s picture, so it loads again (a pose whose details were edited, an image moved to the Recycle Bin).</summary>
    public void Forget(string path) => pictures.Forget(path);

    private IDalamudTextureWrap? Get(string path, bool pose) => disposed ? null : pictures.Get(path, pose, ImGui.GetFrameCount());

    private async Task<IDalamudTextureWrap?> Read(string path)
    {
        if (new FileInfo(path).Length > MaximumImageBytes)
            return null;
        return await Small(await File.ReadAllBytesAsync(path).ConfigureAwait(false)).ConfigureAwait(false);
    }

    private async Task<IDalamudTextureWrap?> Held(string pose)
    {
        // A scene's picture is its Image (P8.5), in a file that may be larger than a pose; a group pose's too.
        var scene = string.Equals(Path.GetExtension(pose), SceneRecords.Extension, StringComparison.OrdinalIgnoreCase);
        var group = string.Equals(Path.GetExtension(pose), PoseLibrary.GroupExtension, StringComparison.OrdinalIgnoreCase);
        long maximum = scene ? SceneRecords.MaximumBytes : group ? GroupPoses.MaximumBytes : PoseFiles.MaximumBytes;
        if (new FileInfo(pose).Length > maximum)
            return null;
        var bytes = await File.ReadAllBytesAsync(pose).ConfigureAwait(false);
        return (scene || group ? PoseLibrary.EmbeddedImage(bytes, "Image", maximum) : PoseLibrary.EmbeddedImage(bytes)) is { } image
            ? await Small(image).ConfigureAwait(false)
            : null;
    }

    /// <summary>The image at most <see cref="Edge"/> pixels on its longer side; none for one too large to decode (<see cref="ImageHeader.TooLarge"/>).</summary>
    private async Task<IDalamudTextureWrap?> Small(byte[] image)
    {
        if (ImageHeader.TooLarge(image))
            return null;
        var full = await textures.CreateFromImageAsync(image, DebugName).ConfigureAwait(false);
        var scale = (float)Edge / Math.Max(full.Width, full.Height);
        if (scale >= 1)
            return full;
        try
        {
            var args = new TextureModificationArgs
            {
                NewWidth = Math.Max(1, (int)(full.Width * scale)),
                NewHeight = Math.Max(1, (int)(full.Height * scale)),
            };
            return await textures.CreateFromExistingTextureAsync(full, args, true, DebugName).ConfigureAwait(false);
        }
        finally
        {
            full.Dispose();
        }
    }

    /// <summary>Lets go of every picture, and of the ones still loading once they are made.</summary>
    public void Clear() => pictures.Clear();

    public void Dispose()
    {
        disposed = true;
        Clear();
    }
}
