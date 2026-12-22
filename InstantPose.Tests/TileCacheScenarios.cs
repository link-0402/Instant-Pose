using InstantPose.Tests.Support;
using InstantPose.Windows;

namespace InstantPose.Tests;

/// <summary>The library's tile pictures: two loading at a time, whether their tiles are still drawn or not, and the old ones let go.</summary>
internal static class TileCacheScenarios
{
    public static void Run()
    {
        Scenarios.Run(TwoAtATime);
        Scenarios.Run(ScrolledAwayWhileLoading);
        Scenarios.Run(FailedOffScreen);
        Scenarios.Run(OldOnesLetGo);
        Scenarios.Run(DroppedWhileLoading);
    }

    private sealed class Picture : IDisposable
    {
        public volatile bool Disposed;
        public void Dispose() => Disposed = true;
    }

    /// <summary>A cache whose loads the scenario finishes itself.</summary>
    private sealed class Rig
    {
        private readonly Dictionary<string, TaskCompletionSource<Picture?>> loads = [];
        public readonly TileCache<Picture> Cache;
        public int Frame = 1;

        public Rig(int kept = 100, int grace = 10) => Cache = new((path, _) =>
        {
            lock (loads)
                return (loads[path] = new()).Task;
        }, 2, kept, grace);

        public int Started { get { lock (loads) return loads.Count; } }

        public Picture? Get(string path) => Cache.Get(path, false, Frame);

        public bool Loading(string path) { lock (loads) return loads.ContainsKey(path); }

        /// <summary>Draws the tiles until <paramref name="until"/> holds: loads run and end on other threads.</summary>
        public bool Draw(Func<bool> until, params string[] paths) => Draw(3000, until, paths);

        public bool Draw(int milliseconds, Func<bool> until, params string[] paths) => SpinWait.SpinUntil(() =>
        {
            foreach (var path in paths)
                Get(path);
            return until();
        }, milliseconds);

        public Picture Finish(string path)
        {
            var picture = new Picture();
            Source(path).SetResult(picture);
            return picture;
        }

        public TaskCompletionSource<Picture?> Source(string path) { lock (loads) return loads[path]; }
    }

    static void TwoAtATime()
    {
        var rig = new Rig();
        Assertions.Check(rig.Draw(() => rig.Loading("a") && rig.Loading("b"), "a", "b", "c"), "the first two drawn start to load");
        Assertions.Check(!rig.Draw(100, () => rig.Loading("c"), "a", "b", "c") && rig.Get("a") == null, "the third waits, and nothing shows yet");
        var a = rig.Finish("a");
        Assertions.Check(rig.Draw(() => rig.Get("a") == a && rig.Loading("c"), "a", "b", "c"), "one done: it shows and the third starts");
    }

    static void ScrolledAwayWhileLoading()
    {
        var rig = new Rig();
        rig.Draw(() => rig.Loading("a") && rig.Loading("b"), "a", "b");
        // Another folder: a and b are never drawn again while they load.
        rig.Frame++;
        var a = rig.Finish("a");
        rig.Finish("b");
        Assertions.Check(rig.Draw(() => rig.Loading("c") && rig.Loading("d"), "c", "d"), "two pictures done off screen give their places up");
        var c = rig.Finish("c");
        Assertions.Check(rig.Draw(() => rig.Get("c") == c, "c", "d"), "and the drawn ones show");
        Assertions.Check(rig.Get("a") == a && rig.Started == 4, "one drawn again shows at once, not loaded twice");
    }

    static void FailedOffScreen()
    {
        var rig = new Rig();
        rig.Draw(() => rig.Loading("a") && rig.Loading("b"), "a", "b");
        rig.Source("a").SetException(new IOException("gone"));
        rig.Source("b").SetResult(null);
        Assertions.Check(rig.Draw(() => rig.Loading("c") && rig.Loading("d"), "c", "d"), "a failed one and one with no picture give theirs up too");
        rig.Finish("c");
        rig.Finish("d");
        rig.Draw(() => rig.Get("c") != null && rig.Get("d") != null);
        Assertions.Check(rig.Get("a") == null && rig.Get("b") == null && rig.Started == 4, "neither is tried again");
    }

    static void OldOnesLetGo()
    {
        var rig = new Rig(kept: 2);
        rig.Draw(() => rig.Loading("a") && rig.Loading("b"), "a", "b");
        // a and b end off screen, so only the loading of the next ones takes them in.
        var a = rig.Finish("a");
        var b = rig.Finish("b");
        rig.Frame += 5;
        rig.Draw(() => rig.Loading("c") && rig.Loading("d"), "c", "d");
        var c = rig.Finish("c");
        rig.Draw(() => rig.Get("c") == c);
        rig.Frame += 9;
        rig.Get("b");
        rig.Draw(() => rig.Loading("e"), "e");
        Assertions.Check(a.Disposed && !b.Disposed && !c.Disposed, "over the number kept: the one not drawn for longest goes");
        Assertions.Check(rig.Get("b") == b && rig.Get("c") == c, "the others still show");
    }

    static void DroppedWhileLoading()
    {
        var rig = new Rig();
        rig.Draw(() => rig.Loading("a") && rig.Loading("b"), "a", "b");
        rig.Cache.Forget("a");
        Assertions.Check(rig.Draw(() => rig.Loading("c"), "c"), "a forgotten one gives its place up");
        var a = rig.Finish("a");
        Assertions.Check(SpinWait.SpinUntil(() => a.Disposed, 3000), "and is disposed once made");
        var c = rig.Finish("c");
        rig.Draw(() => rig.Get("c") == c);
        rig.Cache.Clear();
        var b = rig.Finish("b");
        Assertions.Check(c.Disposed && SpinWait.SpinUntil(() => b.Disposed, 3000), "closing lets go of the loaded and the loading");
        Assertions.Check(rig.Draw(() => rig.Loading("d") && rig.Loading("e"), "d", "e"), "and loading starts afresh");
    }
}
