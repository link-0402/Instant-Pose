using System.Net.Http.Headers;
using System.Security.Cryptography;

namespace InstantPose.ImagePose;

/// <summary>Where the model files stand: missing, downloading (bytes done of the total), ready, or failed with the reason in plain words.</summary>
internal enum ModelState
{
    Missing,
    Downloading,
    Ready,
    Failed,
}

internal sealed record ModelStatus(ModelState State, long Done = 0, long Total = 0, string? Problem = null);

/// <summary>
/// A file pose from picture downloads: its name, its size in bytes, its SHA-256 (lower-case hex) or null when only its size is pinned, and
/// whether the runtime needs it (the licence text doesn't).
/// </summary>
internal sealed record ModelFile(string Name, long Size, string? Sha256, bool Required = true);

/// <summary>Opens a download's body; the HTTP part is <see cref="ImagePoseModels.Http"/>, the tests give their own.</summary>
internal delegate Task<Stream> ModelFetch(Uri url, CancellationToken token);

/// <summary>
/// InstantHMR's model files for pose from picture: the network and the body graph, pinned by size and SHA-256 at one revision of the model
/// repository, and its licence text (size only) beside them. They live in the plugin's own folder (<see cref="DefaultFolder"/>) unless the
/// user picked a folder that has them (<see cref="UserFolder"/>), which is only ever read: nothing in it is deleted or written. A download
/// goes to the plugin's folder, each file to <c>name.part</c> hashed while written, and is renamed only when its size and hash match; a part
/// file is deleted on any failure and on cancel. Nothing is fetched without a call to <see cref="Download"/>, which the consent asks for.
/// The status is read on the framework thread and set from the download's task. No game access: the offline tests compile this file with
/// a fetch of their own.
/// </summary>
internal sealed class ImagePoseModels(string defaultFolder, Func<string?> userFolder, ModelFetch fetch, IReadOnlyList<ModelFile>? files = null)
{
    /// <summary>The model repository's revision the files are pinned to.</summary>
    public const string Revision = "fcde80ffe1181c946ef99251484c80083e8faede";

    public const string ModelCard = "https://huggingface.co/momolesang/InstantHMR";

    public const string LicenceUrl = $"{ModelCard}/blob/{Revision}/LICENSE";

    public static readonly ModelFile Network = new(ImagePoseRuntime.NetworkFile, 129_345_069, "937dbcc55a9ab6e8236dd5212ff02d57e94fed6e11fcc27d78ca70d81ea9efe5");

    public static readonly ModelFile Body = new(ImagePoseRuntime.BodyFile, 12_676_712, "eca2224d724f91b9e4f4bd7c86f6eafc74ab59ff0494bfb462e375cd04dac0fb");

    public static readonly ModelFile Licence = new("LICENSE", 8_204, null, Required: false);

    /// <summary>The files a download fetches, in order.</summary>
    public static readonly ModelFile[] Pinned = [Network, Body, Licence];

    /// <summary>The files this store downloads and checks: <see cref="Pinned"/> unless the tests give their own.</summary>
    public IReadOnlyList<ModelFile> Files { get; } = files ?? Pinned;

    private IEnumerable<ModelFile> Required => Files.Where(file => file.Required);

    /// <summary>The two model files' size, 142 MB as the consent says.</summary>
    public static long ModelBytes => Network.Size + Body.Size;

    public static Uri UrlOf(ModelFile file) => new($"{ModelCard}/resolve/{Revision}/{file.Name}");

    private const string PartSuffix = ".part";

    private volatile ModelStatus status = new(ModelState.Missing);
    private int downloading;

    public string DefaultFolder => defaultFolder;

    /// <summary>The folder the user picked, or null for the plugin's own.</summary>
    public string? UserFolder => userFolder();

    /// <summary>The folder the files are read from.</summary>
    public string Folder => UserFolder ?? defaultFolder;

    public ModelStatus Status => status;

    public bool Ready => status.State == ModelState.Ready;

    /// <summary>
    /// Looks again whether both model files are in <see cref="Folder"/> at their pinned sizes (their hashes are checked before a runtime is
    /// made, <see cref="Verify"/>): ready or missing. A download under way, or a failure, stays as it is. Cheap; the framework thread.
    /// </summary>
    public void Refresh()
    {
        if (status.State is ModelState.Downloading or ModelState.Failed)
            return;
        status = new ModelStatus(Present(Folder) ? ModelState.Ready : ModelState.Missing);
    }

    /// <summary>Forgets a failure, then looks again (<see cref="Refresh"/>).</summary>
    public void Reset()
    {
        if (status.State == ModelState.Failed)
            status = new ModelStatus(ModelState.Missing);
        Refresh();
    }

    private bool Present(string folder) =>
        Required.All(file => new FileInfo(Path.Combine(folder, file.Name)) is { Exists: true } info && info.Length == file.Size);

    /// <summary>
    /// Why the model files in <paramref name="folder"/> can't be used, or null when both are there with their pinned sizes and hashes.
    /// Reads about 142 MB, so off the framework thread.
    /// </summary>
    public string? Verify(string folder, CancellationToken token)
    {
        foreach (var file in Required)
        {
            var path = Path.Combine(folder, file.Name);
            var info = new FileInfo(path);
            if (!info.Exists)
                return $"{file.Name} isn't in {folder}.";
            if (info.Length != file.Size)
                return $"{file.Name} in {folder} isn't the expected file (its size is {info.Length:N0} bytes, not {file.Size:N0}).";
            try
            {
                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16);
                if (Hex(SHA256.HashData(stream)) != file.Sha256)
                    return $"{file.Name} in {folder} isn't the expected file (its contents differ).";
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                return $"Couldn't read {file.Name}: {error.Message}";
            }
            token.ThrowIfCancellationRequested();
        }
        return null;
    }

    /// <summary>The files can't be used, and why (a folder picked whose files don't match, a check before a run); <see cref="Reset"/> forgets it.</summary>
    public void Fail(string problem)
    {
        if (status.State != ModelState.Downloading)
            status = new ModelStatus(ModelState.Failed, Problem: problem);
    }

    /// <summary>
    /// Downloads every file not already in the plugin's folder (with its pinned size and hash), each through a part file: ready when all are
    /// there; failed with why; back to missing when cancelled. Refused while one runs and while the user's own folder is in use.
    /// </summary>
    public async Task Download(CancellationToken token)
    {
        if (UserFolder != null)
        {
            status = new ModelStatus(ModelState.Failed, Problem: "Your own model folder is in use. Switch back to the plugin's folder to download.");
            return;
        }
        if (Interlocked.Exchange(ref downloading, 1) == 1)
            return;
        var total = Files.Sum(file => file.Size);
        long done = 0;
        try
        {
            status = new ModelStatus(ModelState.Downloading, 0, total);
            Directory.CreateDirectory(defaultFolder);
            foreach (var file in Files)
            {
                var path = Path.Combine(defaultFolder, file.Name);
                if (!Has(path, file, token))
                    await Fetch(file, path, done, total, token).ConfigureAwait(false);
                done += file.Size;
                status = new ModelStatus(ModelState.Downloading, done, total);
            }
            status = new ModelStatus(ModelState.Ready);
        }
        catch (OperationCanceledException)
        {
            status = new ModelStatus(ModelState.Missing);
            Refresh();
        }
        catch (Exception error)
        {
            status = new ModelStatus(ModelState.Failed, Problem: error is DownloadException ? error.Message : $"The download failed: {error.Message}");
        }
        finally
        {
            Volatile.Write(ref downloading, 0);
        }
    }

    // Whether the file is there already as pinned (a download that stopped after it).
    private static bool Has(string path, ModelFile file, CancellationToken token)
    {
        var info = new FileInfo(path);
        if (!info.Exists || info.Length != file.Size)
            return false;
        if (file.Sha256 == null)
            return true;
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16);
        token.ThrowIfCancellationRequested();
        return Hex(SHA256.HashData(stream)) == file.Sha256;
    }

    private sealed class DownloadException(string message) : Exception(message);

    private async Task Fetch(ModelFile file, string path, long before, long total, CancellationToken token)
    {
        var part = path + PartSuffix;
        try
        {
            using (var body = await fetch(UrlOf(file), token).ConfigureAwait(false))
            using (var output = new FileStream(part, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16, useAsync: true))
            using (var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
            {
                var buffer = new byte[1 << 16];
                long written = 0;
                int read;
                while ((read = await body.ReadAsync(buffer, token).ConfigureAwait(false)) > 0)
                {
                    written += read;
                    if (written > file.Size)
                        throw new DownloadException($"{file.Name} didn't match the expected file (it is larger), so it wasn't kept.");
                    hash.AppendData(buffer, 0, read);
                    await output.WriteAsync(buffer.AsMemory(0, read), token).ConfigureAwait(false);
                    status = new ModelStatus(ModelState.Downloading, before + written, total);
                }
                if (written != file.Size)
                    throw new DownloadException($"{file.Name} didn't match the expected file (it is {written:N0} bytes, not {file.Size:N0}), so it wasn't kept.");
                if (file.Sha256 != null && Hex(hash.GetHashAndReset()) != file.Sha256)
                    throw new DownloadException($"{file.Name} didn't match the expected file (its contents differ), so it wasn't kept.");
            }
            File.Move(part, path, overwrite: true);
        }
        catch
        {
            try
            {
                File.Delete(part);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                // Left for the next download, which writes over it.
            }
            throw;
        }
    }

    /// <summary>
    /// Deletes the files a download put in the plugin's folder (and any part file), never a file of the user's folder; then looks again
    /// (<see cref="Refresh"/>). Null when done, else why not (a download running, a file in use): every file it can delete is deleted.
    /// </summary>
    public string? DeleteDownloaded()
    {
        if (Volatile.Read(ref downloading) == 1)
            return "Wait for the download to finish or cancel it first.";
        var kept = new List<string>();
        foreach (var path in Downloaded())
            try
            {
                File.Delete(path);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                kept.Add(Path.GetFileName(path));
            }
        status = new ModelStatus(ModelState.Missing);
        Refresh();
        return kept.Count == 0 ? null : $"Couldn't delete {string.Join(", ", kept)}: in use or read-only. Restart the game and try again.";
    }

    /// <summary>Whether the plugin's folder holds any downloaded file, a part file a stopped download left included.</summary>
    public bool HasDownloaded => Downloaded().Any();

    // The plugin's folder's files a download writes, and their part files, that are there.
    private IEnumerable<string> Downloaded() =>
        Files.SelectMany(file => new[] { Path.Combine(defaultFolder, file.Name), Path.Combine(defaultFolder, file.Name + PartSuffix) }).Where(File.Exists);

    private static string Hex(byte[] hash) => Convert.ToHexString(hash).ToLowerInvariant();

    /// <summary>
    /// The HTTP fetch: a GET that follows the redirect to the download's CDN, with a generic user agent (the plugin's name and version) and
    /// no other header that says who asks. The body is read as it arrives.
    /// </summary>
    public static ModelFetch Http(HttpClient client) => async (url, token) =>
    {
        var response = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            response.Dispose();
            throw new HttpRequestException($"the server answered {(int)response.StatusCode} {response.ReasonPhrase}");
        }
        return await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
    };

    /// <summary>The client for <see cref="Http"/>: redirects followed, no cookies, the plugin's user agent; disposed with the plugin.</summary>
    public static HttpClient Client()
    {
        var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = true, UseCookies = false }) { Timeout = Timeout.InfiniteTimeSpan };
        var version = typeof(ImagePoseModels).Assembly.GetName().Version?.ToString(3) ?? "1.0.0";
        client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("InstantPose", version));
        return client;
    }
}
