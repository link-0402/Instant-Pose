using System.Runtime.InteropServices;

namespace InstantPose.Posing;

/// <summary>
/// Moves files and folders to the Windows Recycle Bin, so a delete can be undone there. The shell asks before deleting a file
/// for good, on a drive without a Recycle Bin. It runs on a thread of its own, so that question never stops the game.
/// Copied from Instant Edit's <c>Services/RecycleBin.cs</c> (f0de8cf7). No game access: the offline tests compile this file.
/// </summary>
internal static partial class RecycleBin
{
    private const uint Delete = 3;
    private const ushort Silent = 0x4, NoConfirmation = 0x10, AllowUndo = 0x40, NoErrorUi = 0x400, WantNukeWarning = 0x4000;

    // SHFILEOPSTRUCTW as 64-bit Windows lays it out.
    [StructLayout(LayoutKind.Sequential)]
    private unsafe struct FileOperation
    {
        public nint Window;
        public uint Function;
        public char* From;
        public char* To;
        public ushort Flags;
        public int Aborted;
        public nint NameMappings;
        public char* ProgressTitle;
    }

    [LibraryImport("shell32.dll", EntryPoint = "SHFileOperationW")]
    private static partial int SHFileOperation(ref FileOperation operation);

    /// <summary>Moves <paramref name="path"/> to the Recycle Bin; fails with the reason when it is still there afterwards.</summary>
    public static Task MoveAsync(string path) => Run(() => Move(path));

    /// <summary>
    /// Moves the folder at <paramref name="path"/> to the Recycle Bin and waits for it, without ever asking or showing an error window: on a
    /// drive without a Recycle Bin the shell deletes it for good. Fails with the reason when it is still there afterwards, whole when a file
    /// in it is in use.
    /// </summary>
    public static void MoveFolder(string path) => Run(() =>
    {
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        if (!Directory.Exists(full))
            throw new DirectoryNotFoundException($"The folder is gone: {full}");
        var (result, aborted) = Shell(full, Silent | NoConfirmation | AllowUndo | NoErrorUi);
        if (result != 0 || aborted || Directory.Exists(full))
            throw new IOException($"Couldn't move the folder to the Recycle Bin (error {result}).");
    }).GetAwaiter().GetResult();

    private static Task Run(Action move)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        // The shell wants a single-threaded apartment.
        var thread = new Thread(() =>
        {
            try
            {
                move();
                done.SetResult();
            }
            catch (Exception e)
            {
                done.SetException(e);
            }
        }) { IsBackground = true, Name = "InstantPose.RecycleBin" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return done.Task;
    }

    private static void Move(string path)
    {
        var full = Path.GetFullPath(path);
        if (!File.Exists(full))
            throw new FileNotFoundException("The file is gone.", full);
        var (result, aborted) = Shell(full, Silent | NoConfirmation | AllowUndo | NoErrorUi | WantNukeWarning);
        if (aborted)
            throw new OperationCanceledException("The file was kept.");
        if (result != 0 || File.Exists(full))
            throw new IOException($"Couldn't move the file to the Recycle Bin (error {result}).");
    }

    private static unsafe (int Result, bool Aborted) Shell(string full, int flags)
    {
        // The shell reads a list of paths, each ended by a null and the list by another.
        var from = full + "\0\0";
        fixed (char* list = from)
        {
            var operation = new FileOperation { Function = Delete, From = list, Flags = (ushort)flags };
            var result = SHFileOperation(ref operation);
            return (result, operation.Aborted != 0);
        }
    }
}
