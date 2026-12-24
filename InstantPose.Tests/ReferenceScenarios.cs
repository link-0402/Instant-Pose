using System.Numerics;
using InstantPose.ImagePose;
using InstantPose.Tests.Support;
using InstantPose.Windows;

namespace InstantPose.Tests;

/// <summary>
/// Reference images (P7.10) without the game or Dalamud: the view maths (<see cref="ReferenceView"/>: fit, zoom, pan, turn and their clamps),
/// an image's own clamps, and <see cref="ReferenceImages"/>' checks and lifetime over a fake texture source whose loads finish when a test says:
/// a load taken, failed or empty; a close, GPose's end and the unload, each before and after a load arrives, freeing every picture exactly once.
/// </summary>
internal static class ReferenceScenarios
{
    public static void Run()
    {
        Scenarios.Run(Fit);
        Scenarios.Run(Corners);
        Scenarios.Run(AreaFollowsTheView);
        Scenarios.Run(Clamps);
        Scenarios.Run(ImageClamps);
        Scenarios.Run(Refusals);
        Scenarios.Run(OpenSeveral);
        Scenarios.Run(LoadTaken);
        Scenarios.Run(LoadFails);
        Scenarios.Run(CloseWhileLoading);
        Scenarios.Run(GPoseEnd);
        Scenarios.Run(Unload);
    }

    private sealed class FakeTexture(int width, int height) : IReferenceTexture
    {
        public int Width { get; } = width;
        public int Height { get; } = height;
        public int Disposed { get; private set; }
        public void Dispose() => Disposed++;
    }

    private sealed class FakeSource : IReferenceTextureSource
    {
        public IReadOnlyCollection<string> Extensions { get; } = new HashSet<string> { ".png", ".jpg", ".tex" };
        public Dictionary<string, long> Files { get; } = [];
        public List<(string Path, TaskCompletionSource<IReferenceTexture> Load, CancellationToken Stop)> Loads { get; } = [];
        public bool Throws { get; set; }

        public long? Length(string path) => Files.TryGetValue(path, out var length) ? length : null;

        public Task<IReferenceTexture> Load(string path, CancellationToken stop)
        {
            if (Throws)
                throw new InvalidOperationException("the decoder is gone");
            var load = new TaskCompletionSource<IReferenceTexture>();
            Loads.Add((path, load, stop));
            return load.Task;
        }

        /// <summary>A file of <paramref name="length"/> bytes at a made-up path.</summary>
        public string File(string name, long length = 1000)
        {
            var path = $@"C:\refs\{name}";
            Files[path] = length;
            return path;
        }
    }

    private static (ReferenceImages Images, FakeSource Source, Func<bool> SetGPose) Make(bool gposing = true)
    {
        var source = new FakeSource();
        var state = gposing;
        return (new ReferenceImages(source, () => state), source, () => state = !state);
    }

    private static bool Near(Vector2 a, Vector2 b) => Vector2.Distance(a, b) < 1e-3f;

    private static bool Near(float a, float b) => MathF.Abs(a - b) < 1e-4f;

    static void Fit()
    {
        var available = new Vector2(400, 400);
        Assertions.Check(Near(ReferenceView.FitSize(new Vector2(200, 100), available, 1), new Vector2(400, 200)),
            "fit: a wide picture fills the window's width at zoom 1, keeping its shape");
        Assertions.Check(Near(ReferenceView.FitSize(new Vector2(100, 400), available, 1), new Vector2(100, 400)),
            "fit: a tall picture fills the window's height");
        Assertions.Check(Near(ReferenceView.FitSize(new Vector2(200, 100), available, 2), new Vector2(800, 400)) &&
                         Near(ReferenceView.FitSize(new Vector2(200, 100), available, 0.5f), new Vector2(200, 100)),
            "fit: the zoom scales the fitted size");
        Assertions.Check(ReferenceView.FitSize(Vector2.Zero, available, 1) == Vector2.Zero && ReferenceView.FitSize(new Vector2(10, 10), new Vector2(0, 50), 1) == Vector2.Zero &&
                         ReferenceView.FitSize(new Vector2(10, -1), available, 1) == Vector2.Zero && ReferenceView.FitSize(new Vector2(0, 10), available, 1) == Vector2.Zero &&
                         ReferenceView.FitSize(new Vector2(10, 10), new Vector2(50, 0), 1) == Vector2.Zero,
            "fit: an empty picture or window shows nothing");
    }

    static void Corners()
    {
        var texture = new Vector2(200, 100);
        var available = new Vector2(400, 400);
        var plain = ReferenceView.Corners(texture, available, 1, Vector2.Zero, 0)!;
        Assertions.Check(Near(plain[0], new Vector2(0, 100)) && Near(plain[1], new Vector2(400, 100)) && Near(plain[2], new Vector2(400, 300)) && Near(plain[3], new Vector2(0, 300)),
            "corners: unturned and unpanned, the fitted picture is centred, top left first and clockwise");
        var panned = ReferenceView.Corners(texture, available, 1, new Vector2(30, -20), 0)!;
        Assertions.Check(panned.Zip(plain).All(pair => Near(pair.First, pair.Second + new Vector2(30, -20))), "corners: the pan moves every corner by itself");
        var zoomed = ReferenceView.Corners(texture, available, 2, Vector2.Zero, 0)!;
        Assertions.Check(Near(zoomed[0], new Vector2(-200, 0)) && Near(zoomed[2], new Vector2(600, 400)), "corners: the zoom grows the picture about the window's centre");
        var turned = ReferenceView.Corners(texture, available, 1, Vector2.Zero, 90)!;
        Assertions.Check(Near(turned[0], new Vector2(300, 0)) && Near(turned[1], new Vector2(300, 400)) && Near(turned[2], new Vector2(100, 400)) && Near(turned[3], new Vector2(100, 0)),
            "corners: 90 degrees turns the picture clockwise on screen about its centre (its top left goes to the top right)");
        var half = ReferenceView.Corners(texture, available, 1, new Vector2(10, 10), 180)!;
        Assertions.Check(Near(half[0], plain[2] + new Vector2(10, 10)) && Near(half[2], plain[0] + new Vector2(10, 10)),
            "corners: 180 degrees swaps opposite corners, about the panned centre");
        Assertions.Check(ReferenceView.Corners(Vector2.Zero, available, 1, Vector2.Zero, 0) == null && ReferenceView.Corners(texture, Vector2.Zero, 1, Vector2.Zero, 0) == null,
            "corners: nothing to draw without a picture or a window");
    }

    static void AreaFollowsTheView()
    {
        var texture = new Vector2(200, 100);
        var available = new Vector2(400, 400);
        bool Shows(PictureArea area, float zoom, Vector2 pan, float degrees, Vector2 min, Vector2 max) =>
            ReferenceView.AreaBox(texture, available, zoom, pan, degrees, area) is var (a, b) && Vector2.Distance(a, min) < 0.01f && Vector2.Distance(b, max) < 0.01f;

        // Unturned, the picture covers (0, 100) to (400, 300), 2 screen pixels to each of its own.
        var area = ReferenceView.Area(texture, available, 1, Vector2.Zero, 0, new Vector2(300, 260), new Vector2(200, 120))!.Value;
        Assertions.Check(Near(area.Centre, new Vector2(0.625f, 0.45f)) && Near(area.Size, new Vector2(0.25f, 0.35f)),
            "area: a drag from any corner gives the box's centre on the picture and its size over the longer side");
        Assertions.Check(Shows(area, 1, Vector2.Zero, 0, new Vector2(200, 120), new Vector2(300, 260)), "area: it shows where it was drawn");
        Assertions.Check(Shows(area, 2, new Vector2(10, -20), 0, new Vector2(210, 20), new Vector2(410, 300)), "area: the zoom and the pan move it with the picture");
        // A quarter turn clockwise about (200, 200) takes the box's centre from (250, 190) to (210, 250).
        Assertions.Check(Shows(area, 1, Vector2.Zero, 90, new Vector2(160, 180), new Vector2(260, 320)), "area: turned, it stays on the same spot of the picture, upright");
        foreach (var degrees in new[] { 0f, 30f, 90f, 200f })
        {
            var (from, to) = (new Vector2(150, 170), new Vector2(230, 240));
            var drawn = ReferenceView.Area(texture, available, 1.5f, new Vector2(-15, 25), degrees, from, to)!.Value;
            Assertions.Check(Shows(drawn, 1.5f, new Vector2(-15, 25), degrees, from, to), $"area: drawn on a picture zoomed, panned and turned {degrees} degrees, it shows where it was drawn");
        }
        var cut = ReferenceView.Area(texture, available, 1, Vector2.Zero, 0, new Vector2(-50, 0), new Vector2(100, 200))!.Value;
        Assertions.Check(Shows(cut, 1, Vector2.Zero, 0, new Vector2(0, 100), new Vector2(100, 200)), "area: cut to the picture");
        Assertions.Check(ReferenceView.Area(texture, available, 1, Vector2.Zero, 0, new Vector2(50, 150), new Vector2(53, 152)) == null &&
                         ReferenceView.Area(texture, available, 1, Vector2.Zero, 0, new Vector2(50, 10), new Vector2(200, 90)) == null &&
                         ReferenceView.Area(texture, Vector2.Zero, 1, Vector2.Zero, 0, Vector2.Zero, new Vector2(50, 50)) == null,
            "area: a click, a drag beside the picture and an empty window draw none");
    }

    static void Clamps()
    {
        Assertions.Check(ReferenceView.ClampZoom(0) == ReferenceView.MinZoom && ReferenceView.ClampZoom(9) == ReferenceView.MaxZoom && ReferenceView.ClampZoom(2.5f) == 2.5f,
            "zoom: clamped to 0.1 to 5");
        Assertions.Check(Near(ReferenceView.ZoomByWheel(1, 2), 1.2f) && Near(ReferenceView.ZoomByWheel(1, -1), 0.9f),
            "wheel: each notch is 0.1 (Brio's step)");
        Assertions.Check(ReferenceView.ZoomByWheel(4.95f, 1) == ReferenceView.MaxZoom && ReferenceView.ZoomByWheel(0.15f, -1) == ReferenceView.MinZoom,
            "wheel: the zoom stays inside its range");
        Assertions.Check(ReferenceView.ClampOpacity(0) == ReferenceView.MinOpacity && ReferenceView.ClampOpacity(2) == 1 && ReferenceView.ClampOpacity(0.5f) == 0.5f,
            "opacity: clamped to 0.1 (Brio's floor) to 1");
        Assertions.Check(ReferenceView.WrapDegrees(-90) == 270 && ReferenceView.WrapDegrees(360) == 0 && Near(ReferenceView.WrapDegrees(725), 5) &&
                         ReferenceView.WrapDegrees(0) == 0 && Near(ReferenceView.WrapDegrees(359.5f), 359.5f) && ReferenceView.WrapDegrees(-720) == 0,
            "rotation: wrapped into 0 to 360");
        Assertions.Check(ReferenceView.WrapDegrees(-0.000001f) == 0, "rotation: a hair below 0 that rounds up to 360 comes back as 0, never 360");
        var window = new Vector2(400, 300);
        Assertions.Check(ReferenceView.ClampPan(new Vector2(500, -500), window, new Vector2(100, 100)) == new Vector2(200, -150),
            "pan: a picture smaller than the window keeps its centre inside the window");
        Assertions.Check(ReferenceView.ClampPan(new Vector2(5000, -5000), window, new Vector2(2000, 1000)) == new Vector2(1000, -500),
            "pan: a picture larger than the window keeps covering the window's centre");
        Assertions.Check(ReferenceView.ClampPan(new Vector2(-150, 120), window, new Vector2(100, 100)) == new Vector2(-150, 120),
            "pan: a pan inside the limit stays as it is");
    }

    static void ImageClamps()
    {
        var image = new ReferenceImage(1, @"C:\refs\pose.png");
        Assertions.Check(image.Name == "pose.png" && image.Zoom == 1 && image.Opacity == 1 && image.Rotation == 0 && !image.Locked && image.Loading,
            "image: opens at zoom 1, fully opaque, unturned, unlocked and loading");
        image.Zoom = 50;
        image.Opacity = -1;
        image.Rotation = -30;
        Assertions.Check(image.Zoom == ReferenceView.MaxZoom && image.Opacity == ReferenceView.MinOpacity && image.Rotation == 330,
            "image: its setters clamp the zoom and opacity and wrap the turn");
        image.Zoom = float.NaN;
        image.Opacity = float.PositiveInfinity;
        image.Rotation = float.NegativeInfinity;
        Assertions.Check(image.Zoom == ReferenceView.MaxZoom && image.Opacity == ReferenceView.MinOpacity && image.Rotation == 330,
            "image: a number that isn't finite leaves the value as it was");
    }

    static void Refusals()
    {
        var (images, source, toggle) = Make(gposing: false);
        var png = source.File("pose.png");
        Assertions.Check(images.Open(png, out var outside) == null && outside!.Contains("GPose") && images.Problem == outside && source.Loads.Count == 0,
            "refused: outside GPose, with the reason kept for the World tab, and nothing loaded");
        toggle();
        Assertions.Check(images.Open(source.File("pose.gif"), out var format) == null && format!.Contains("pose.gif") && format.Contains(".png") && format.Contains(".tex"),
            "refused: a format the source doesn't decode, naming the ones it does");
        Assertions.Check(images.Open(@"C:\refs\missing.png", out var missing) == null && missing!.Contains("not found"), "refused: a file that isn't there");
        Assertions.Check(images.Open(source.File("empty.png", 0), out var empty) == null && empty!.Contains("empty"), "refused: an empty file");
        Assertions.Check(images.Open(source.File("huge.png", ReferenceImages.MaxBytes + 1), out var huge) == null && huge!.Contains("64 MB limit") && huge.Contains("huge.png"),
            "refused: a file over 64 MB, by its length, before any read");
        Assertions.Check(source.Loads.Count == 0 && images.Images.Count == 0, "refused: no refusal starts a load or adds an image");
        Assertions.Check(images.Open(source.File("edge.PNG", ReferenceImages.MaxBytes), out var edge) != null && edge == null && images.Problem == null,
            "taken: exactly 64 MB, the extension's case ignored, and the last problem cleared");
        for (var i = 1; i < ReferenceImages.MaxOpen; i++)
            images.Open(source.File($"more{i}.jpg"), out _);
        Assertions.Check(images.Images.Count == ReferenceImages.MaxOpen &&
                         images.Open(source.File("one-more.png"), out var full) == null && full!.Contains($"{ReferenceImages.MaxOpen}"),
            "refused: a seventeenth image while sixteen are open");
        Assertions.Check(images.Filter == "Images{.jpg,.png,.tex}" && images.Extensions.SequenceEqual([".jpg", ".png", ".tex"]),
            "filter: the source's formats, in order, as the file dialog's filter");
    }

    static void OpenSeveral()
    {
        var (images, source, _) = Make();
        var opened = images.OpenAll([source.File("a.png"), source.File("b.gif"), @"C:\refs\gone.png", source.File("c.jpg")]);
        Assertions.Check(opened == 2 && images.Images.Select(image => image.Name).SequenceEqual(["a.png", "c.jpg"]),
            "several: the dialog's pick opens each file it can, in order");
        Assertions.Check(images.Problem is { } problem && problem.Split('\n').Length == 2 && problem.Contains("b.gif") && problem.Contains("gone.png"),
            "several: every refusal is kept, one per line");
        Assertions.Check(images.Images.Select(image => image.Id).SequenceEqual([1, 2]), "several: ids count up from 1 for the images opened");
        images.OpenAll([source.File("d.png")]);
        Assertions.Check(images.Problem == null, "several: a pick with no refusal clears the problem");
    }

    static void LoadTaken()
    {
        var (images, source, _) = Make();
        var image = images.Open(source.File("pose.png"), out _)!;
        images.Poll();
        Assertions.Check(image.Loading && images.Images.Count == 1 && source.Loads.Count == 1 && !source.Loads[0].Stop.IsCancellationRequested,
            "load: the image waits while its load runs");
        var texture = new FakeTexture(640, 480);
        source.Loads[0].Load.SetResult(texture);
        Assertions.Check(image.Loading, "load: a finished load is taken only by the poll, on the framework thread");
        images.Poll();
        Assertions.Check(!image.Loading && image.Texture == texture && texture.Disposed == 0 && images.Find(image.Id) == image,
            "load: the poll shows the picture");
        Assertions.Check(images.Close(image.Id) && texture.Disposed == 1 && images.Images.Count == 0 && image.Texture == null,
            "close: the picture is freed and the image gone");
        Assertions.Check(!images.Close(image.Id) && texture.Disposed == 1, "close: a second close finds nothing and frees nothing");
        images.CloseAll();
        images.Dispose();
        Assertions.Check(texture.Disposed == 1, "close: no later exit frees it again");
    }

    static void LoadFails()
    {
        var (images, source, _) = Make();
        images.Open(source.File("broken.png"), out _);
        source.Loads[0].Load.SetException(new InvalidDataException("not a PNG"));
        images.Poll();
        Assertions.Check(images.Images.Count == 0 && images.Problem == "broken.png: not a PNG", "failed: the image goes, with the loader's reason");
        images.Open(source.File("flat.png"), out _);
        var flat = new FakeTexture(0, 10);
        source.Loads[1].Load.SetResult(flat);
        images.Poll();
        Assertions.Check(images.Images.Count == 0 && flat.Disposed == 1 && images.Problem!.Contains("no size"), "failed: a picture with no size is freed and refused");
        images.Open(source.File("one.png"), out _);
        images.Open(source.File("two.png"), out _);
        source.Loads[2].Load.SetException(new IOException("locked"));
        source.Loads[3].Load.SetException(new IOException("gone"));
        images.Poll();
        Assertions.Check(images.Problem is { } both && both.Contains("one.png: locked") && both.Contains("two.png: gone"), "failed: two failing together are both named");
        source.Throws = true;
        var thrown = images.Open(source.File("throws.png"), out var why);
        Assertions.Check(thrown != null && why == null, "failed: a source that throws at once still opens the image");
        images.Poll();
        Assertions.Check(images.Images.Count == 0 && images.Problem == "throws.png: the decoder is gone", "failed: its error comes out at the next poll");
    }

    static void CloseWhileLoading()
    {
        var (images, source, _) = Make();
        var image = images.Open(source.File("slow.png"), out _)!;
        Assertions.Check(images.Close(image.Id) && source.Loads[0].Stop.IsCancellationRequested && images.Images.Count == 0,
            "closed while loading: the load is cancelled and the image gone");
        var late = new FakeTexture(10, 10);
        source.Loads[0].Load.SetResult(late);
        images.Poll();
        Assertions.Check(late.Disposed == 1 && images.Images.Count == 0, "closed while loading: the picture that arrives later is freed, once");
        var failing = images.Open(source.File("fails.png"), out _)!;
        images.Close(failing.Id);
        source.Loads[1].Load.SetException(new IOException("late"));
        images.Poll();
        Assertions.Check(images.Problem == null, "closed while loading: a load that fails after its close is no problem");
        var finished = images.Open(source.File("done.png"), out _)!;
        var waiting = new FakeTexture(5, 5);
        source.Loads[2].Load.SetResult(waiting);
        images.Close(finished.Id);
        Assertions.Check(waiting.Disposed == 1, "closed after the load finished but before the poll: freed at the close");
        images.Poll();
        Assertions.Check(waiting.Disposed == 1 && images.Images.Count == 0, "closed after the load finished: the poll doesn't take it back");
    }

    static void GPoseEnd()
    {
        var (images, source, toggle) = Make();
        images.Open(source.File("a.png"), out _);
        images.Open(source.File("b.png"), out _);
        images.Open(source.File("c.png"), out _);
        FakeTexture a = new(10, 10), b = new(10, 10), c = new(10, 10);
        source.Loads[0].Load.SetResult(a);
        source.Loads[1].Load.SetResult(b);
        images.Poll();
        images.GPoseChanged(true);
        Assertions.Check(images.Images.Count == 3 && a.Disposed == 0, "GPose: entering it closes nothing");
        toggle();
        images.GPoseChanged(false);
        Assertions.Check(images.Images.Count == 0 && a.Disposed == 1 && b.Disposed == 1 && source.Loads[2].Stop.IsCancellationRequested,
            "GPose end: every image closes, every picture freed, the running load cancelled");
        source.Loads[2].Load.SetResult(c);
        images.Poll();
        Assertions.Check(c.Disposed == 1 && images.Images.Count == 0, "GPose end: the load that finishes after it is freed");
        Assertions.Check(images.Open(source.File("d.png"), out var outside) == null && outside!.Contains("GPose"), "GPose end: nothing opens until GPose again");
        toggle();
        Assertions.Check(images.Open(source.File("e.png"), out _)!.Id == 4, "GPose again: images open, the ids still counting up");
    }

    static void Unload()
    {
        var (images, source, _) = Make();
        images.Open(source.File("a.png"), out _);
        images.Open(source.File("b.png"), out _);
        FakeTexture a = new(10, 10), b = new(10, 10);
        source.Loads[0].Load.SetResult(a);
        images.Poll();
        images.Dispose();
        Assertions.Check(images.Images.Count == 0 && a.Disposed == 1 && source.Loads[1].Stop.IsCancellationRequested, "unload: every picture freed, the running load cancelled");
        source.Loads[1].Load.SetResult(b);
        Assertions.Check(b.Disposed == 1, "unload: a load that finishes after it is freed when it arrives, without a poll");
        Assertions.Check(images.Open(source.File("c.png"), out var why) == null && why!.Contains("unloading") && source.Loads.Count == 2,
            "unload: nothing opens after it");
        images.Dispose();
        images.GPoseChanged(false);
        Assertions.Check(a.Disposed == 1 && b.Disposed == 1, "unload: a second dispose or a GPose end after it frees nothing twice");
    }
}
