using System.Globalization;
using InstantPose.Graphics;

namespace InstantPose.Game;

/// <summary>
/// Saves pictures as PNG files on a worker thread, named by the date and time and never over a file that is there. Pure file work: the offline
/// tests compile this file.
/// </summary>
internal static class PictureSaver
{
    /// <summary>Where pictures go unless the user picked a folder: Instant Pose in their Pictures.</summary>
    public static string DefaultFolder
    {
        get
        {
            var pictures = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);
            if (pictures.Length == 0)
                pictures = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Pictures");
            return Path.Combine(pictures, "Instant Pose");
        }
    }

    /// <summary>Writes the picture into <paramref name="folder"/>, made when it isn't there; the task never fails, it says why instead.</summary>
    public static Task<PictureSaved> Save(StillPicture picture, string folder, DateTime taken) => Task.Run(() => Write(picture, folder, taken));

    internal static PictureSaved Write(StillPicture picture, string folder, DateTime taken)
    {
        string? partial = null;
        try
        {
            if (!Path.IsPathFullyQualified(folder))
                return new PictureSaved(null, "the folder isn't a full path.");
            Directory.CreateDirectory(folder);
            var name = taken.ToString("yyyy-MM-dd HH-mm-ss", CultureInfo.InvariantCulture);
            // Written beside its place first, so a save cut short leaves no broken picture under a picture's name.
            var writing = Path.Combine(folder, $"{name} {Guid.NewGuid():N}.tmp");
            using (var stream = new FileStream(writing, FileMode.CreateNew, FileAccess.Write))
            {
                partial = writing;
                PngFile.Write(stream, picture);
            }
            for (var number = 1; ; number++)
            {
                var path = Path.Combine(folder, number == 1 ? $"{name}.png" : $"{name} ({number}).png");
                if (File.Exists(path))
                    continue;
                try
                {
                    File.Move(writing, path, overwrite: false);
                }
                catch (IOException) when (File.Exists(path))
                {
                    // Taken in between: the next number.
                    continue;
                }
                partial = null;
                return new PictureSaved(path, null);
            }
        }
        catch (Exception error)
        {
            return new PictureSaved(null, error.Message);
        }
        finally
        {
            Delete(partial);
        }
    }

    private static void Delete(string? path)
    {
        if (path == null)
            return;
        try
        {
            File.Delete(path);
        }
        catch (Exception)
        {
            // Left behind: a .tmp file, never a picture's name.
        }
    }
}
