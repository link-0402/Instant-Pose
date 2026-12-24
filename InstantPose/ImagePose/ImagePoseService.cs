using System.Text.RegularExpressions;
using Dalamud.Interface.Textures;
using Dalamud.Plugin.Services;
using InstantPose.Posing;
using InstantPose.Windows;

namespace InstantPose.ImagePose;

/// <summary>
/// Pose from picture in the plugin: the model files (<see cref="ImagePoseModels"/>, downloaded only after the consent), one
/// <see cref="ImagePoseRuntime"/> made on first use off the framework thread and closed when GPose ends and on unload, and the estimate of a
/// reference picture run as the pose file panel's source (<see cref="ImportPreview.LoadPicture"/>), so cancel, preview, Apply and undo are
/// a file import's. The picture's pixels are read back, scaled down, from the texture its window holds, through a reference of our own to it,
/// so the picture may close meanwhile. One estimate at a time: a new one (any new source) cancels the last, and GPose's end cancels it too.
/// A picture asked for before the consent was given or the files are there waits for them, and starts once they are ready; it is dropped
/// when the user closes the consent, the files fail while it is closed, the picture closes, GPose ends or another source begins. With no actor picked by then
/// it is refused with a plain line. Every failure ends as one plain line in the import panel. Framework thread, but for the estimate's task.
/// </summary>
internal sealed class ImagePoseService : IDisposable
{
    // A path in an exception's message, for the log: a drive or UNC path up to the next quote or line end, the rest of the line with it,
    // since a folder's name may have spaces and where it ends can't be told.
    private static readonly Regex Paths = new(@"[A-Za-z]:[\\/][^""'<>|\r\n]*|\\\\[^""'<>|\r\n]+", RegexOptions.CultureInvariant);

    private readonly Configuration config;
    private readonly Action save;
    private readonly IFramework framework;
    private readonly ITextureReadbackProvider readback;
    private readonly ReferenceImages images;
    private readonly Func<PoseEditor?> editor;
    private readonly Func<ImportPreview?> import;
    private readonly Action showImport;
    private readonly string nativeFolder;
    private readonly IPluginLog log;
    private readonly HttpClient client = ImagePoseModels.Client();
    private readonly CancellationTokenSource stop = new();
    private readonly Lock gate = new();
    private ImagePoseRuntime? runtime;
    private string? runtimeFolder;
    // Counts the runtime's closes: an estimate that made its runtime across one (GPose ended, the folder changed, the files deleted) keeps none.
    private int epoch;
    private CancellationTokenSource? work;
    // The estimate's own cancel, for GPose's end; the import panel's token cancels it for a new source.
    private CancellationTokenSource? estimate;
    // The picture asked for while the files were missing or the consent not given, taken up once they are ready, and the import panel's
    // Begun count then: another source begun drops it.
    private int? pending;
    private int pendingBegun;
    // The waiting picture's file name when FromFile opened it: a load that fails then says so in the panel.
    private string? pendingFile;
    private bool checking;
    // The downloaded files being deleted: the status still reads ready until it is done, so no estimate starts meanwhile.
    private bool deleting;
    private bool disposed;

    /// <summary>Whether a folder the user picked is being checked.</summary>
    public bool Checking => checking;

    /// <summary>Whether the downloaded files are being deleted.</summary>
    public bool Deleting => deleting;

    /// <summary>Whether the consent window is open: a picture waiting on it stays through a failure there.</summary>
    public Func<bool>? ConsentOpen { get; set; }

    public ImagePoseService(Configuration config, Action save, IFramework framework, ITextureReadbackProvider readback, ReferenceImages images,
        Func<PoseEditor?> editor, Func<ImportPreview?> import, Action showImport, string configFolder, string nativeFolder, IPluginLog log)
    {
        this.config = config;
        this.save = save;
        this.framework = framework;
        this.readback = readback;
        this.images = images;
        this.editor = editor;
        this.import = import;
        this.showImport = showImport;
        this.nativeFolder = nativeFolder;
        this.log = log;
        Models = new ImagePoseModels(Path.Combine(configFolder, "ImagePose"), () => config.ImagePoseFolder, ImagePoseModels.Http(client));
        Models.Refresh();
    }

    public ImagePoseModels Models { get; }

    /// <summary>Whether the user accepted the download and the licence (the consent).</summary>
    public bool Accepted => config.ImagePoseAccepted;

    /// <summary>Opens the consent; with true, for a picture waiting on it (closed by itself once the files are ready).</summary>
    public Action<bool>? ShowConsent { get; set; }

    /// <summary>What the settings block last did or why not (a delete refused, a folder checked), null before.</summary>
    public string? Message { get; private set; }

    /// <summary>Why a picture can't be posed from now, or null.</summary>
    public string? Refusal => import() == null || editor() is not { } posing ? "Instant Pose hasn't started yet."
        : posing.Actor == null ? "Pick an actor to pose first." : null;

    /// <summary>
    /// "Pose from this picture": the posing window opens on the pose file panel, then the estimate starts, or waits for the consent and the
    /// files (<see cref="ShowConsent"/>), then starts by itself.
    /// </summary>
    public void FromPicture(ReferenceImage image)
    {
        if (Refusal != null || disposed || import() is not { } panel)
            return;
        showImport();
        panel.Seen();
        // A new try forgets an old failure; files that don't match fail again at their check.
        Models.Reset();
        pendingFile = null;
        // A picture still loading waits too, without the consent when the files are ready.
        if (!Accepted || !Models.Ready || deleting || image.Loading)
        {
            pending = image.Id;
            pendingBegun = panel.Begun;
            if (!Accepted || !Models.Ready || deleting)
                ShowConsent?.Invoke(true);
            return;
        }
        pending = null;
        Start(image);
    }

    /// <summary>
    /// "From picture" with no reference picture open: the picked file opens as one, then <see cref="FromPicture"/> poses from it once it has
    /// loaded; a file refused or failing to load says why in the pose file panel.
    /// </summary>
    public void FromFile(string path)
    {
        if (Refusal != null || disposed || import() is not { } panel)
            return;
        var name = Path.GetFileName(path);
        if (images.Open(path, out var why) is not { } image)
        {
            showImport();
            panel.Refuse(name, why ?? $"{name}: couldn't open it.");
            return;
        }
        FromPicture(image);
        if (pending == image.Id)
            pendingFile = name;
    }

    /// <summary>The user closed the consent: the picture waiting on it is dropped (a download under way goes on).</summary>
    public void Declined() => pending = null;

    /// <summary>
    /// Once a tick: a picture waiting on the files starts once they are ready and checked, or is refused when no actor is picked then; it
    /// is dropped when it closed, another source began or the files failed with the consent closed. It waits while files are deleted.
    /// </summary>
    public void Tick(IFramework _)
    {
        if (pending is not { } id)
            return;
        // A failure while the consent is open keeps it waiting: a retry there goes on with it (closing the consent drops it).
        if (images.Find(id) == null || import() is not { } panel || panel.Begun != pendingBegun ||
            Models.Status.State == ModelState.Failed && ConsentOpen?.Invoke() != true)
        {
            if (pendingFile is { } file && images.Find(id) == null && import() is { } refused && refused.Begun == pendingBegun)
                refused.Refuse(file, images.Problem ?? $"{file}: couldn't load it.");
            pending = null;
            pendingFile = null;
            return;
        }
        if (Models.Status.State != ModelState.Ready || !Accepted || checking || deleting || images.Find(id) is not { Texture: not null } image)
            return;
        pending = null;
        pendingFile = null;
        showImport();
        panel.Seen();
        if (Refusal is { } refusal)
            panel.Refuse(image.Name, refusal);
        else
            Start(image);
    }

    private void Start(ReferenceImage image)
    {
        if (import() is not { } panel)
            return;
        var (id, degrees, area, label) = (image.Id, image.Rotation, image.Area, image.Name);
        // Not disposed: an estimate before may still link its token.
        var closed = (estimate = new CancellationTokenSource()).Token;
        panel.LoadPicture(label, token => Estimate(id, degrees, area, label, closed, token));
    }

    /// <summary>
    /// The estimate's task: the picture read back, the runtime made (its files checked once), both graphs, the source. Cancelled by
    /// <paramref name="token"/> (a new source), <paramref name="closed"/> (GPose ended) or the unload; plain lines for every failure.
    /// </summary>
    private ImportSource Estimate(int id, float degrees, PictureArea? area, string label, CancellationToken closed, CancellationToken token)
    {
        try
        {
            using var any = CancellationTokenSource.CreateLinkedTokenSource(token, closed, stop.Token);
            var (spec, raw) = Readback(id, area, any.Token);
            var rgba = ImagePoseMath.Rgba(raw, spec.Width, spec.Height, spec.Pitch, spec.DxgiFormat);
            any.Token.ThrowIfCancellationRequested();
            return ImagePoseImport.Estimate(Runtime(any.Token), rgba, spec.Width, spec.Height, degrees, label, any.Token, area: area);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception error)
        {
            if (stop.IsCancellationRequested)
                throw new InvalidOperationException("Instant Pose is unloading.");
            if (closed.IsCancellationRequested)
                throw new InvalidOperationException("Cancelled: GPose ended.");
            Log(error);
            throw new InvalidOperationException(ImagePoseImport.Problem(error));
        }
    }

    /// <summary>
    /// The picture's pixels as R8G8B8A8, its size <see cref="ImagePoseMath.ReadbackSize"/>'s for <paramref name="area"/> (scaled and converted
    /// by the GPU, so a large picture isn't copied whole), through a reference of our own to its texture, released when read.
    /// </summary>
    internal (RawImageSpecification Spec, byte[] Raw) Readback(int id, PictureArea? area, CancellationToken token)
    {
        // Started on the framework thread, where the picture's texture lives; its task is awaited there (never blocking it), this thread waits.
        var read = framework.RunOnTick(() =>
        {
            if (images.Find(id)?.Texture is not DalamudReferenceTexture { Wrap: var wrap })
                throw new InvalidOperationException("The picture was closed.");
            var (width, height) = ImagePoseMath.ReadbackSize(wrap.Width, wrap.Height, area);
            var own = wrap.CreateWrapSharingLowLevelResource();
            try
            {
                var args = new TextureModificationArgs { DxgiFormat = ImagePoseMath.ReadbackFormat, NewWidth = width, NewHeight = height };
                return readback.GetRawImageAsync(own, args, leaveWrapOpen: false, token);
            }
            catch
            {
                own.Dispose();
                throw;
            }
        }, cancellationToken: token);
        return read.WaitAsync(token).GetAwaiter().GetResult();
    }

    /// <summary>
    /// The runtime for the files' folder: made on first use, its files' hashes checked first (outside the lock, so a close never waits on
    /// it). Closed meanwhile (<see cref="Close"/>), none is made: the estimate fails instead of leaving one loaded.
    /// </summary>
    private ImagePoseRuntime Runtime(CancellationToken token)
    {
        var folder = Models.Folder;
        int seen;
        lock (gate)
        {
            if (runtime != null && runtimeFolder == folder)
                return runtime;
            seen = epoch;
        }
        if (Models.Verify(folder, token) is { } problem)
        {
            _ = framework.RunOnFrameworkThread(() => Models.Fail(problem));
            throw new InvalidOperationException(problem);
        }
        ImagePoseRuntime? old;
        ImagePoseRuntime made;
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (epoch != seen)
            {
                token.ThrowIfCancellationRequested();
                throw new InvalidOperationException("The model was closed while its files were checked. Try again.");
            }
            if (runtime != null && runtimeFolder == folder)
                return runtime;
            old = runtime;
            made = runtime = new ImagePoseRuntime(folder, nativeFolder);
            runtimeFolder = folder;
        }
        Retire(old);
        return made;
    }

    /// <summary>The runtime closed (GPose ended, the folder changed); the next estimate makes it again. A run under way is stopped, off the framework thread.</summary>
    public void Close() => Retire(Detach());

    // The runtime let go of, for the caller to dispose; an estimate checking its files meanwhile keeps none.
    private ImagePoseRuntime? Detach()
    {
        lock (gate)
        {
            epoch++;
            var old = runtime;
            runtime = null;
            runtimeFolder = null;
            return old;
        }
    }

    private static void Retire(ImagePoseRuntime? old)
    {
        if (old != null)
            Task.Run(old.Dispose);
    }

    /// <summary>GPose ended: the estimate under way is cancelled, a picture waiting is dropped (the pictures close too), and the runtime closes.</summary>
    public void GPoseChanged(bool gposing)
    {
        if (gposing)
            return;
        pending = null;
        estimate?.Cancel();
        Close();
    }

    /// <summary>A failure for the log: its type and its message with the paths taken out (the folders' names are the user's).</summary>
    private void Log(Exception error)
    {
        while (error is TypeInitializationException or AggregateException && error.InnerException != null)
            error = error.InnerException!;
        var message = error.Message;
        foreach (var folder in new[] { Models.Folder, Models.DefaultFolder, nativeFolder })
            if (folder.Length > 0)
                message = message.Replace(folder, "<folder>", StringComparison.OrdinalIgnoreCase);
        log.Warning("Pose from picture failed: {Type}: {Message}", error.GetType().Name, Paths.Replace(message, "<path>"));
    }

    // ---- The model files ----

    /// <summary>Accepts the consent and downloads the files into the plugin's folder (off the framework thread).</summary>
    public void Download()
    {
        Accept();
        Message = null;
        checking = false;
        Models.Reset();
        var token = Restart();
        _ = Task.Run(() => Models.Download(token), token);
    }

    public void CancelDownload() => work?.Cancel();

    /// <summary>
    /// Accepts the consent and checks <paramref name="folder"/>'s files (off the framework thread): when they match, the folder is used (the
    /// plugin's own folder picked counts as none); when not, why, and the folder in use stays. Nothing in it is written or deleted.
    /// </summary>
    public void UseFolder(string folder)
    {
        Accept();
        Message = null;
        var token = Restart();
        folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        checking = true;
        _ = Task.Run(() =>
        {
            string? problem;
            try
            {
                problem = Models.Verify(folder, token);
            }
            catch (Exception error)
            {
                problem = error is OperationCanceledException ? null : $"Couldn't check the files: {error.Message}";
                if (problem == null)
                {
                    _ = framework.RunOnFrameworkThread(() => checking = false);
                    return;
                }
            }
            _ = framework.RunOnFrameworkThread(() =>
            {
                checking = false;
                if (disposed || token.IsCancellationRequested)
                    return;
                if (problem != null)
                {
                    Models.Fail(problem);
                    return;
                }
                var own = string.Equals(folder, Path.TrimEndingDirectorySeparator(Path.GetFullPath(Models.DefaultFolder)), StringComparison.OrdinalIgnoreCase);
                config.ImagePoseFolder = own ? null : folder;
                save();
                Close();
                Models.Reset();
                Message = $"Using the model files in {folder}.";
            });
        }, token);
    }

    /// <summary>Back to the plugin's own folder for the files.</summary>
    public void UsePluginFolder()
    {
        config.ImagePoseFolder = null;
        save();
        Close();
        Models.Reset();
        Message = null;
    }

    /// <summary>
    /// Deletes the downloaded files and part files (never the user's folder), off the framework thread: the runtime closed completely first,
    /// so its sessions hold none of them; a file that can't be deleted is said.
    /// </summary>
    public void DeleteDownloaded()
    {
        var old = Detach();
        Message = "Deleting the downloaded model files…";
        deleting = true;
        _ = Task.Run(() =>
        {
            string? problem;
            try
            {
                old?.Dispose();
                problem = Models.DeleteDownloaded();
            }
            catch (Exception error)
            {
                problem = $"Couldn't delete the model files ({error.GetType().Name}).";
            }
            _ = framework.RunOnFrameworkThread(() =>
            {
                deleting = false;
                Message = problem ?? "Deleted the downloaded model files.";
            });
        });
    }

    private void Accept()
    {
        if (config.ImagePoseAccepted)
            return;
        config.ImagePoseAccepted = true;
        save();
    }

    private CancellationToken Restart()
    {
        work?.Cancel();
        work?.Dispose();
        work = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
        return work.Token;
    }

    /// <summary>The unload: the download and the estimate stopped, the runtime closed now (its run under way stopped first, not waited for to its end).</summary>
    public void Dispose()
    {
        disposed = true;
        pending = null;
        stop.Cancel();
        estimate?.Cancel();
        Detach()?.Dispose();
        client.Dispose();
    }
}
