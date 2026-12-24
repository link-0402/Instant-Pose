using System.Numerics;
using InstantPose.ImagePose;

namespace InstantPose.Windows;

/// <summary>A reference image's picture once loaded: its size in pixels, and what frees it.</summary>
internal interface IReferenceTexture : IDisposable
{
    int Width { get; }
    int Height { get; }
}

/// <summary>Where the pictures come from: the formats it decodes, a file's length, and the file decoded off the framework thread.</summary>
internal interface IReferenceTextureSource
{
    /// <summary>The file extensions it decodes, lower case with the dot.</summary>
    IReadOnlyCollection<string> Extensions { get; }

    /// <summary>The file's length in bytes, or null when there is no such file.</summary>
    long? Length(string path);

    /// <summary>Reads and decodes the file; the task fails with the reason. The caller owns the texture.</summary>
    Task<IReferenceTexture> Load(string path, CancellationToken stop);
}

/// <summary>
/// The view maths of a reference image's window, after Brio's <c>Services/ReferenceImageService.cs</c> (<c>DrawZoomedImage</c>, GPL-3.0): the
/// picture fitted inside the window at zoom 1 and centred, then scaled by the zoom, moved by the pan and turned about its centre. Brio's wheel
/// step (0.1) and opacity floor (10%); one zoom range here (0.1 to 5) for the wheel and the slider, and a pan that keeps half the window or half
/// the picture covered.
/// </summary>
internal static class ReferenceView
{
    public const float MinZoom = 0.1f, MaxZoom = 5f, WheelStep = 0.1f;
    public const float MinOpacity = 0.1f, MaxOpacity = 1f;

    public static float ClampZoom(float zoom) => Math.Clamp(zoom, MinZoom, MaxZoom);

    public static float ClampOpacity(float opacity) => Math.Clamp(opacity, MinOpacity, MaxOpacity);

    /// <summary>The zoom after the wheel's notches, clamped.</summary>
    public static float ZoomByWheel(float zoom, float wheel) => ClampZoom(zoom + wheel * WheelStep);

    /// <summary>Degrees wrapped into [0, 360).</summary>
    public static float WrapDegrees(float degrees)
    {
        var wrapped = degrees % 360f;
        if (wrapped < 0)
            wrapped += 360f;
        return wrapped >= 360f ? 0f : wrapped;
    }

    /// <summary>The picture's size on screen: fitted inside <paramref name="available"/> at zoom 1, keeping its shape; zero when either is empty.</summary>
    public static Vector2 FitSize(Vector2 texture, Vector2 available, float zoom)
    {
        if (texture.X <= 0 || texture.Y <= 0 || available.X <= 0 || available.Y <= 0)
            return Vector2.Zero;
        var scale = MathF.Min(available.X / texture.X, available.Y / texture.Y) * zoom;
        return texture * scale;
    }

    /// <summary>
    /// The pan, per axis, at most half the larger of the window and the picture (unturned) from the centre: a picture smaller than the window
    /// keeps its centre inside it, a larger one keeps covering the window's centre.
    /// </summary>
    public static Vector2 ClampPan(Vector2 pan, Vector2 available, Vector2 size)
    {
        var limit = Vector2.Max(available, size) * 0.5f;
        return Vector2.Clamp(pan, -limit, limit);
    }

    /// <summary>
    /// The picture's four corners (top left, top right, bottom right, bottom left of the texture) relative to the window's content corner: centred,
    /// moved by <paramref name="pan"/> and turned clockwise on screen by <paramref name="degrees"/> about the picture's centre. Null when nothing shows.
    /// </summary>
    public static Vector2[]? Corners(Vector2 texture, Vector2 available, float zoom, Vector2 pan, float degrees)
    {
        var size = FitSize(texture, available, zoom);
        if (size == Vector2.Zero)
            return null;
        var centre = available * 0.5f + pan;
        var radians = degrees * MathF.PI / 180f;
        var (sin, cos) = MathF.SinCos(radians);
        var half = size * 0.5f;
        Vector2 Turn(Vector2 v) => centre + new Vector2(v.X * cos - v.Y * sin, v.X * sin + v.Y * cos);
        return [Turn(new(-half.X, -half.Y)), Turn(new(half.X, -half.Y)), Turn(new(half.X, half.Y)), Turn(new(-half.X, half.Y))];
    }

    /// <summary>The smallest box a drag draws, a side in screen pixels: less is a click.</summary>
    public const float MinArea = 8f;

    /// <summary>
    /// The picture's area under a box dragged between two points of the window (relative to its content corner), cut to the picture; null when
    /// less than <see cref="MinArea"/> of it lies on the picture.
    /// </summary>
    public static PictureArea? Area(Vector2 texture, Vector2 available, float zoom, Vector2 pan, float degrees, Vector2 from, Vector2 to)
    {
        var size = FitSize(texture, available, zoom);
        if (size == Vector2.Zero)
            return null;
        var view = new PictureView((int)texture.X, (int)texture.Y, degrees);
        var scale = size.X / texture.X;
        var shown = new Vector2((float)view.ShownWidth, (float)view.ShownHeight) * 0.5f;
        var centre = available * 0.5f + pan;
        var (a, b) = ((from - centre) / scale + shown, (to - centre) / scale + shown);
        var area = view.Area(a.X, a.Y, b.X, b.Y);
        return area is { } drawn && MathF.Min(drawn.Size.X, drawn.Size.Y) * MathF.Max(size.X, size.Y) >= MinArea ? area : null;
    }

    /// <summary>Where <paramref name="area"/> shows: its top left and bottom right relative to the window's content corner. Null when nothing shows.</summary>
    public static (Vector2 Min, Vector2 Max)? AreaBox(Vector2 texture, Vector2 available, float zoom, Vector2 pan, float degrees, PictureArea area)
    {
        var size = FitSize(texture, available, zoom);
        if (size == Vector2.Zero)
            return null;
        var view = new PictureView((int)texture.X, (int)texture.Y, degrees);
        var box = view.Box(area);
        var scale = size.X / texture.X;
        var origin = available * 0.5f + pan - new Vector2((float)view.ShownWidth, (float)view.ShownHeight) * 0.5f * scale;
        return (origin + new Vector2((float)box.X1, (float)box.Y1) * scale, origin + new Vector2((float)box.X2, (float)box.Y2) * scale);
    }
}

/// <summary>One open reference image: its file, its picture once loaded, and its view. Framework thread.</summary>
internal sealed class ReferenceImage(int id, string path)
{
    private float zoom = 1f;
    private float opacity = 1f;
    private float rotation;

    public int Id { get; } = id;

    public string Path { get; } = path;

    public string Name { get; } = System.IO.Path.GetFileName(path);

    /// <summary>The picture, null while it loads.</summary>
    public IReferenceTexture? Texture { get; internal set; }

    public bool Loading => Texture == null;

    /// <summary>The zoom, clamped to <see cref="ReferenceView.MinZoom"/> to <see cref="ReferenceView.MaxZoom"/>; a number that isn't finite is ignored.</summary>
    public float Zoom
    {
        get => zoom;
        set
        {
            if (float.IsFinite(value))
                zoom = ReferenceView.ClampZoom(value);
        }
    }

    /// <summary>The opacity, clamped to <see cref="ReferenceView.MinOpacity"/> to 1; a number that isn't finite is ignored.</summary>
    public float Opacity
    {
        get => opacity;
        set
        {
            if (float.IsFinite(value))
                opacity = ReferenceView.ClampOpacity(value);
        }
    }

    /// <summary>The turn in degrees, clockwise on screen, wrapped into [0, 360); a number that isn't finite is ignored.</summary>
    public float Rotation
    {
        get => rotation;
        set
        {
            if (float.IsFinite(value))
                rotation = ReferenceView.WrapDegrees(value);
        }
    }

    /// <summary>The picture's offset from the window's centre, in pixels.</summary>
    public Vector2 Pan { get; set; }

    /// <summary>The box drawn around the person pose from picture reads; null for the whole picture.</summary>
    public PictureArea? Area { get; set; }

    /// <summary>The next drag draws <see cref="Area"/> instead of moving the window.</summary>
    public bool Marking { get; set; }

    /// <summary>Where the drag drawing <see cref="Area"/> began, relative to the window's content corner.</summary>
    public Vector2 MarkFrom { get; set; }

    /// <summary>Locked: the window lets clicks through and can't be moved or resized; unlocked again from the Reference images popup or the Bridge.</summary>
    public bool Locked { get; set; }

    /// <summary>The drawer's own state: the window placed once, the mouse over it last frame, and a move, pan or box under way.</summary>
    public bool Placed { get; set; }

    public bool Hovered { get; set; }

    public ReferenceDrag Drag { get; set; }
}

internal enum ReferenceDrag
{
    None,
    Move,
    Pan,
    Mark,
}

/// <summary>
/// The open reference images (p7-map row P7.10, decision 7: Brio's windows, kept for the session), after Brio's
/// <c>Services/ReferenceImageService.cs</c> and <c>Capabilities/ReferenceImage/ReferenceImageCapability.cs</c> (GPL-3.0): a file checked first
/// (GPose, how many are open, a format the source decodes, there, not empty and at most <see cref="MaxBytes"/>), then read and decoded off the
/// framework thread; <see cref="Poll"/> takes a finished load on the framework thread, or drops the image with the reason in <see cref="Problem"/>
/// (Brio swallows the error). Nothing is saved. Each picture is freed once: when its image closes, when GPose ends (Brio's choice) and on unload;
/// a load still running then is cancelled and its picture freed when it arrives.
/// </summary>
internal sealed class ReferenceImages(IReferenceTextureSource source, Func<bool> inGPose) : IDisposable
{
    /// <summary>The largest file taken, 64 MB.</summary>
    public const long MaxBytes = 64L * 1024 * 1024;

    /// <summary>How many may be open at once.</summary>
    public const int MaxOpen = 16;

    private readonly List<ReferenceImage> images = [];
    private readonly Dictionary<ReferenceImage, (Task<IReferenceTexture> Task, CancellationTokenSource Stop)> loads = [];
    private int nextId = 1;
    private bool disposed;

    /// <summary>The open images, oldest first.</summary>
    public IReadOnlyList<ReferenceImage> Images => images;

    /// <summary>Why the last open was refused or the last load failed; null after an open that started.</summary>
    public string? Problem { get; private set; }

    /// <summary>The formats taken, in order.</summary>
    public IEnumerable<string> Extensions => source.Extensions.Order(StringComparer.Ordinal);

    /// <summary>The formats offered, as the file dialog's filter: <c>Images{.jpg,.png}</c>.</summary>
    public string Filter => $"Images{{{string.Join(",", Extensions)}}}";

    public ReferenceImage? Find(int id) => images.FirstOrDefault(image => image.Id == id);

    /// <summary>Opens each file, as the file dialog's pick; <see cref="Problem"/> keeps every refusal, one per line. How many started.</summary>
    public int OpenAll(IEnumerable<string> paths)
    {
        var refused = new List<string>();
        var opened = 0;
        foreach (var path in paths)
        {
            if (Open(path, out var why) != null)
                opened++;
            else
                refused.Add(why!);
        }
        Problem = refused.Count > 0 ? string.Join("\n", refused) : null;
        return opened;
    }

    /// <summary>Starts loading the file into a new image, or null with why (also kept in <see cref="Problem"/>).</summary>
    public ReferenceImage? Open(string path, out string? problem)
    {
        problem = Refusal(path);
        Problem = problem;
        if (problem != null)
            return null;
        var image = new ReferenceImage(nextId++, path);
        var stop = new CancellationTokenSource();
        Task<IReferenceTexture> load;
        try
        {
            load = source.Load(path, stop.Token);
        }
        catch (Exception error)
        {
            load = Task.FromException<IReferenceTexture>(error);
        }
        images.Add(image);
        loads[image] = (load, stop);
        return image;
    }

    /// <summary>Why the file can't be opened now, or null.</summary>
    private string? Refusal(string path)
    {
        if (disposed)
            return "The plugin is unloading.";
        if (!inGPose())
            return "Reference images only open in GPose.";
        if (images.Count >= MaxOpen)
            return $"Up to {MaxOpen} reference images can be open. Close one first.";
        var name = Path.GetFileName(path);
        if (!source.Extensions.Contains(Path.GetExtension(path).ToLowerInvariant()))
            return $"{name}: unsupported format. Use {string.Join(", ", Extensions)}.";
        return source.Length(path) switch
        {
            null => $"{name}: file not found.",
            0 => $"{name}: the file is empty.",
            > MaxBytes and var length => $"{name}: {length / (1024.0 * 1024):0.#} MB is over the {MaxBytes / (1024 * 1024)} MB limit.",
            _ => null,
        };
    }

    /// <summary>
    /// Takes the loads that finished: the picture shown, or the image closed with why in <see cref="Problem"/> (one line each when several fail
    /// together). Framework thread.
    /// </summary>
    public void Poll()
    {
        var failed = new List<string>();
        foreach (var (image, (task, _)) in loads.Where(pair => pair.Value.Task.IsCompleted).ToList())
        {
            loads.Remove(image);
            if (task.IsCompletedSuccessfully && task.Result is { Width: > 0, Height: > 0 } texture)
            {
                image.Texture = texture;
                continue;
            }
            images.Remove(image);
            if (task.IsCompletedSuccessfully)
            {
                task.Result?.Dispose();
                failed.Add($"{image.Name}: the image has no size.");
            }
            else
                failed.Add($"{image.Name}: {Reason(task)}");
        }
        if (failed.Count > 0)
            Problem = string.Join("\n", failed);
    }

    private static string Reason(Task task) =>
        task.IsCanceled ? "loading was cancelled." : task.Exception?.InnerException?.Message ?? task.Exception?.Message ?? "couldn't load it.";

    /// <summary>Closes the image and frees its picture (one still loading is freed when it arrives). False when no image has the id.</summary>
    public bool Close(int id)
    {
        if (Find(id) is not { } image)
            return false;
        Free(image);
        images.Remove(image);
        return true;
    }

    /// <summary>Closes every image. How many were open.</summary>
    public int CloseAll()
    {
        var count = images.Count;
        foreach (var image in images)
            Free(image);
        images.Clear();
        return count;
    }

    /// <summary>GPose's end closes every image (Brio's choice; p7-map section 5).</summary>
    public void GPoseChanged(bool gposing)
    {
        if (!gposing)
            CloseAll();
    }

    private void Free(ReferenceImage image)
    {
        if (loads.Remove(image, out var load))
        {
            load.Stop.Cancel();
            if (load.Task.IsCompleted)
                DisposeResult(load.Task);
            else
                load.Task.ContinueWith(DisposeResult, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        }
        image.Texture?.Dispose();
        image.Texture = null;
    }

    private static void DisposeResult(Task<IReferenceTexture> task)
    {
        if (task.IsCompletedSuccessfully)
            task.Result?.Dispose();
    }

    /// <summary>The unload: every image closed, and nothing opens after.</summary>
    public void Dispose()
    {
        disposed = true;
        CloseAll();
    }
}
