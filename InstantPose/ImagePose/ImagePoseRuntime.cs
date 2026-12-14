using System.Diagnostics;
using System.Runtime.InteropServices;
using InstantPose.Posing;
using Microsoft.ML.OnnxRuntime;

namespace InstantPose.ImagePose;

/// <summary>What one run of both graphs gives, flat: <c>mhr_params</c> (204), <c>shape_params</c> (45), <c>cam_trans</c> (3, metres),
/// <c>joints_2d</c> (70 x 2, -1..1 over the crop) and the body graph's <c>joints_3d</c> (70 x 3, metres, camera axes).</summary>
internal sealed record ImagePoseOutput(float[] Mhr, float[] Shape, float[] CamTrans, float[] Joints2d, float[] Joints3d);

/// <summary>Which ONNX Runtime the process runs: the library loaded for it, every <c>onnxruntime.dll</c> in the process, its file version and the runtime's own.</summary>
internal sealed record ImagePoseNative(string Loaded, string? FileVersion, string RuntimeVersion, string[] Modules);

/// <summary>
/// InstantHMR medium and the MHR body graph through ONNX Runtime on the CPU. Each session is made on first use from
/// <c>modelFolder</c>; runs take a lock, one at a time, on the caller's thread, which must never be the framework thread. A run's token and
/// <see cref="Dispose"/> stop it between the graph's steps (its <see cref="RunOptions.Terminate"/>), so neither waits for a whole run; a
/// session being made is waited for. The intra-op
/// threads are capped (half the cores, at most 4) and don't spin, so the game keeps its frames. Windows ships an older
/// <c>onnxruntime.dll</c> in System32, which a load by bare name can bind, so the plugin's own (in <c>nativeFolder</c>) is loaded by
/// its full path before the first runtime call, and the runtime's imports are pointed at it (ONNX Runtime's own resolver is turned off;
/// an assembly takes one resolver). A plugin loaded again gets a new managed assembly and sets its resolver again; the native library
/// stays loaded in the process.
/// </summary>
internal sealed class ImagePoseRuntime(string modelFolder, string nativeFolder) : IDisposable
{
    public const string NetworkFile = "instanthmr-medium.onnx", BodyFile = "mhr-body.onnx";

    private const string NativeName = "onnxruntime";

    private static readonly Lock NativeGate = new();
    private static IntPtr nativeHandle;

    private readonly Lock gate = new();
    // Guards the run under way's options, which a token or Dispose stops from another thread, against their disposal.
    private readonly Lock stopGate = new();
    private RunOptions? active;
    private SessionOptions? options;
    private InferenceSession? network, body;
    private volatile bool disposed;

    /// <summary>The intra-op threads each run uses.</summary>
    public static int Threads => Math.Clamp(Environment.ProcessorCount / 2, 1, 4);

    /// <summary>How long making each session took, in milliseconds; null until it is made.</summary>
    public double? NetworkLoadMs { get; private set; }

    public double? BodyLoadMs { get; private set; }

    /// <summary>
    /// Both graphs on a prepared image (<see cref="ImagePoseMath.Tensor"/>, 3 x 288 x 288) and its <see cref="ImagePoseMath.Cliff"/>.
    /// Stopped by <paramref name="token"/> or <see cref="Dispose"/> with an <see cref="OperationCanceledException"/>.
    /// </summary>
    public ImagePoseOutput Run(float[] image, float[] cliff, CancellationToken token = default)
    {
        lock (gate)
        {
            Usable(token);
            var session = Network();
            Usable(token);
            using var imageValue = OrtValue.CreateTensorValueFromMemory(image, [1, 3, ImagePoseMath.Side, ImagePoseMath.Side]);
            using var cliffValue = OrtValue.CreateTensorValueFromMemory(cliff, [1, 3]);
            var (mhr, shape, cam, joints2d) = Stoppable(token, run =>
            {
                using var outputs = session.Run(run, ["image", "cliff_cond"], [imageValue, cliffValue], ["mhr_params", "shape_params", "cam_trans", "joints_2d"]);
                return (outputs[0].GetTensorDataAsSpan<float>().ToArray(), outputs[1].GetTensorDataAsSpan<float>().ToArray(),
                    outputs[2].GetTensorDataAsSpan<float>().ToArray(), outputs[3].GetTensorDataAsSpan<float>().ToArray());
            });
            Usable(token);
            return new ImagePoseOutput(mhr, shape, cam, joints2d, BodyLocked(mhr, shape, token));
        }
    }

    /// <summary>The body graph alone: <c>joints_3d</c> (70 x 3) from <c>mhr_params</c> (204) and <c>shape_params</c> (45).</summary>
    public float[] Body(float[] mhr, float[] shape, CancellationToken token = default)
    {
        lock (gate)
        {
            Usable(token);
            return BodyLocked(mhr, shape, token);
        }
    }

    private float[] BodyLocked(float[] mhr, float[] shape, CancellationToken token)
    {
        var session = BodySession();
        Usable(token);
        using var mhrValue = OrtValue.CreateTensorValueFromMemory(mhr, [1, mhr.Length]);
        using var shapeValue = OrtValue.CreateTensorValueFromMemory(shape, [1, shape.Length]);
        return Stoppable(token, run =>
        {
            using var outputs = session.Run(run, ["mhr_params", "shape_params"], [mhrValue, shapeValue], ["joints_3d"]);
            return outputs[0].GetTensorDataAsSpan<float>().ToArray();
        });
    }

    // Under the lock: neither disposed nor cancelled.
    private void Usable(CancellationToken token)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        token.ThrowIfCancellationRequested();
    }

    /// <summary>
    /// One graph's run on options the token and <see cref="Dispose"/> can stop (<see cref="RunOptions.Terminate"/>, read between the graph's
    /// steps); a run stopped so ends as an <see cref="OperationCanceledException"/>.
    /// </summary>
    private T Stoppable<T>(CancellationToken token, Func<RunOptions, T> graph)
    {
        using var run = new RunOptions();
        lock (stopGate)
            active = run;
        try
        {
            using (token.Register(Stop))
            {
                // A stop that came before the options were active.
                if (disposed || token.IsCancellationRequested)
                    Stop();
                try
                {
                    return graph(run);
                }
                catch (OnnxRuntimeException error) when (disposed || token.IsCancellationRequested)
                {
                    throw new OperationCanceledException("The pose estimate was stopped.", error, token);
                }
            }
        }
        finally
        {
            lock (stopGate)
                active = null;
        }
    }

    // Stops the run under way, if any; from any thread.
    private void Stop()
    {
        lock (stopGate)
            if (active != null)
                active.Terminate = true;
    }

    /// <summary>
    /// The pose in <paramref name="rgba"/> (<paramref name="width"/> x <paramref name="height"/>, 4 bytes a pixel) on <paramref name="reference"/>:
    /// the person in <paramref name="box"/> (the whole image when null) through both graphs, its joints read by
    /// <see cref="ImagePoseMath.Joints"/> and posed by <see cref="JointPose.Build"/> with <see cref="ImagePoseImport.Calibration"/>.
    /// </summary>
    public PoseFile Pose(ReadOnlySpan<byte> rgba, int width, int height, PersonBox? box, PoseFile reference)
    {
        var person = box ?? PersonBox.Whole(width, height);
        var crop = ImagePoseMath.Crop(person);
        var output = Run(ImagePoseMath.Tensor(rgba, width, height, crop), ImagePoseMath.Cliff(person, width, height));
        return JointPose.Build(ImagePoseMath.Joints(output.Joints3d, output.Joints2d, crop, width, height), reference, ImagePoseImport.Calibration);
    }

    /// <summary>The ONNX Runtime the process runs, the native library loaded first if it isn't yet.</summary>
    public ImagePoseNative Describe()
    {
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            var handle = LoadNative();
            var all = Process.GetCurrentProcess().Modules.Cast<ProcessModule>().ToArray();
            // The module at the handle the imports resolve to, as Windows names it (not the path asked for).
            var path = all.FirstOrDefault(module => module.BaseAddress == handle)?.FileName ?? "(not among the process's modules)";
            var modules = all.Where(module => string.Equals(module.ModuleName, NativeName + ".dll", StringComparison.OrdinalIgnoreCase))
                .Select(module => module.FileName).ToArray();
            var fileVersion = File.Exists(path) ? FileVersionInfo.GetVersionInfo(path).FileVersion : null;
            // Asked through the runtime's own imports: System32's older library would answer with its version.
            return new ImagePoseNative(path, fileVersion, OrtEnv.Instance().GetVersionString(), modules);
        }
    }

    private InferenceSession Network()
    {
        if (network == null)
        {
            network = Open(NetworkFile, out var ms);
            NetworkLoadMs = ms;
        }
        return network;
    }

    private InferenceSession BodySession()
    {
        if (body == null)
        {
            body = Open(BodyFile, out var ms);
            BodyLoadMs = ms;
        }
        return body;
    }

    private InferenceSession Open(string file, out double ms)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        var path = Path.Combine(modelFolder, file);
        if (!File.Exists(path))
            throw new FileNotFoundException($"The model {file} isn't in {modelFolder}.", path);
        LoadNative();
        options ??= Options();
        var clock = Stopwatch.StartNew();
        var session = new InferenceSession(path, options);
        ms = clock.Elapsed.TotalMilliseconds;
        return session;
    }

    private static SessionOptions Options()
    {
        var made = new SessionOptions
        {
            IntraOpNumThreads = Threads,
            InterOpNumThreads = 1,
            ExecutionMode = ExecutionMode.ORT_SEQUENTIAL,
            GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL,
        };
        // Idle worker threads sleep rather than spin, so a run doesn't take cores from the game between its steps.
        made.AddSessionConfigEntry("session.intra_op.allow_spinning", "0");
        return made;
    }

    /// <summary>
    /// Loads <c>onnxruntime.dll</c> from <c>nativeFolder</c> by its full path, once per load of this assembly, and points the ONNX Runtime
    /// assembly's imports at it. Returns the library's handle (its base address).
    /// </summary>
    private IntPtr LoadNative()
    {
        lock (NativeGate)
        {
            if (nativeHandle != IntPtr.Zero)
                return nativeHandle;
            var path = Path.Combine(nativeFolder, NativeName + ".dll");
            // Not a FileNotFoundException, which would read as a model file missing.
            if (!File.Exists(path))
                throw new DllNotFoundException($"ONNX Runtime ({NativeName}.dll) isn't beside the plugin in {nativeFolder}.");
            // Read by NativeMethods' static constructor: with it set, the runtime leaves the resolver to us.
            OrtEnv.DisableDllImportResolver = true;
            var handle = NativeLibrary.Load(path);
            NativeLibrary.SetDllImportResolver(typeof(OrtEnv).Assembly, (name, _, _) => IsRuntime(name) ? handle : IntPtr.Zero);
            // Kept at once: an assembly takes one resolver, so a failure below must not set it again on the next try.
            nativeHandle = handle;
            // The official builds have their telemetry events on by default (the package's Privacy.md); off for this process.
            OrtEnv.Instance().DisableTelemetryEvents();
            return handle;
        }
    }

    private static bool IsRuntime(string name) =>
        string.Equals(name, NativeName, StringComparison.OrdinalIgnoreCase) || string.Equals(name, NativeName + ".dll", StringComparison.OrdinalIgnoreCase);

    /// <summary>Closes the sessions: a run under way is stopped first, so this waits only for its current step (or a session being made).</summary>
    public void Dispose()
    {
        disposed = true;
        Stop();
        lock (gate)
        {
            network?.Dispose();
            body?.Dispose();
            options?.Dispose();
            (network, body, options) = (null, null, null);
        }
    }
}
