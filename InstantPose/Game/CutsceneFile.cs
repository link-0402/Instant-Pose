using System.Buffers.Binary;
using System.Numerics;
using System.Text;

namespace InstantPose.Game;

/// <summary>One keyframe of an .xcp file: the camera's position and turn in the base actor's space, and its field of view in radians.</summary>
internal readonly record struct CutsceneKey(Vector3 Position, Quaternion Rotation, float FoV);

/// <summary>An .xcp file's keyframes, read whole: <see cref="CutsceneMaths.FrameRate"/> a second, the first at 0 and the last at <see cref="Duration"/>.</summary>
internal sealed class CutscenePath(IReadOnlyList<CutsceneKey> keys)
{
    public IReadOnlyList<CutsceneKey> Keys { get; } = keys;

    /// <summary>Seconds from the first keyframe to the last; 0 for one keyframe.</summary>
    public double Duration => (Keys.Count - 1) / CutsceneMaths.FrameRate;
}

/// <summary>
/// The XAT camera file reader (row 111 of the adoption plan; Brio's <c>Files/XATCameraFile.cs</c>, GPL-3.0). The format, little-endian:
/// <list type="bullet">
/// <item>bytes 0 to 3: the magic <c>XCP1</c> in ASCII;</item>
/// <item>bytes 4 to 7: the keyframe count N, an unsigned 32-bit integer;</item>
/// <item>then N records of 32 bytes each: the position x, y, z (three float32, metres in the base actor's space), the rotation x, y, z, w (four
/// float32, a unit quaternion: the camera's own turn in that space, <see cref="CutsceneMaths.RotationIsCamera"/>) and the field of view (one
/// float32, radians).</item>
/// </list>
/// Keyframes are 1/30 s apart (Brio's <c>CutsceneManager.FRAME_STEP</c>, 33.33 ms), the first at 0. A file is exactly 8 + 32 N bytes; the
/// sample measured for the P5 map (14 728 bytes) has N = 460 and 460 records. Brio's reader loops N - 1 times and so drops the last keyframe,
/// checks nothing against the file's length and leaves its stream open; this one reads all N, refuses a file whose length isn't the header's,
/// a value that isn't finite, a rotation of length 0 or one too large to normalise (each with its reason), normalises the rotations and closes
/// the file. No game access: the offline tests compile this file.
/// </summary>
internal static class XcpReader
{
    public const string Magic = "XCP1";
    public const int HeaderSize = 8;
    public const int RecordSize = 32;

    /// <summary>The largest file read: half a million keyframes, over four hours at 30 a second.</summary>
    public const long MaxBytes = 16L * 1024 * 1024;

    /// <summary>The keyframes of an .xcp held in <paramref name="bytes"/>, or why it isn't one.</summary>
    public static (CutscenePath? Path, string? Problem) Read(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length < HeaderSize)
            return (null, $"The file is too short to be an .xcp file ({bytes.Length} bytes).");
        if (!bytes[..4].SequenceEqual(Encoding.ASCII.GetBytes(Magic)))
            return (null, "This isn't an XAT camera (.xcp) file.");
        var count = BinaryPrimitives.ReadUInt32LittleEndian(bytes[4..]);
        if (count == 0)
            return (null, "The file has no keyframes.");
        var expected = HeaderSize + (long)RecordSize * count;
        if (bytes.Length < expected)
            return (null, $"The file is incomplete: its header lists {count} keyframes ({expected} bytes), but the file has {bytes.Length} bytes.");
        if (bytes.Length > expected)
            return (null, $"The file is longer than expected: its header lists {count} keyframes ({expected} bytes), but the file has {bytes.Length} bytes.");
        var keys = new CutsceneKey[count];
        for (var i = 0; i < keys.Length; i++)
        {
            var record = bytes.Slice(HeaderSize + RecordSize * i, RecordSize);
            var position = new Vector3(Field(record, 0), Field(record, 1), Field(record, 2));
            var rotation = new Quaternion(Field(record, 3), Field(record, 4), Field(record, 5), Field(record, 6));
            var fov = Field(record, 7);
            // The squared length is finite only when each part is and normalising it can't overflow.
            if (!CameraMaths.Finite(position) || !float.IsFinite(rotation.LengthSquared()) || !float.IsFinite(fov))
                return (null, $"Keyframe {i} has an invalid value.");
            if (!(rotation.LengthSquared() > 1e-12f))
                return (null, $"Keyframe {i} has a rotation of length 0.");
            keys[i] = new CutsceneKey(position, Quaternion.Normalize(rotation), fov);
        }
        return (new CutscenePath(keys), null);
    }

    /// <summary>The keyframes of the .xcp at <paramref name="path"/>, the file closed again, or why not.</summary>
    public static (CutscenePath? Path, string? Problem) ReadFile(string path)
    {
        try
        {
            using var stream = File.OpenRead(path);
            if (stream.Length > MaxBytes)
                return (null, $"The file is too large to be an .xcp file ({stream.Length} bytes).");
            var bytes = new byte[stream.Length];
            stream.ReadExactly(bytes);
            return Read(bytes);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return (null, $"Couldn't read the file: {error.Message}");
        }
    }

    /// <summary>A record's float32 field <paramref name="field"/> (0 to 7).</summary>
    private static float Field(ReadOnlySpan<byte> record, int field) => BinaryPrimitives.ReadSingleLittleEndian(record[(4 * field)..]);

    private static string Printable(ReadOnlySpan<byte> bytes) =>
        string.Concat(bytes.ToArray().Select(value => value is >= 0x20 and < 0x7F ? ((char)value).ToString() : $"\\x{value:X2}"));
}

/// <summary>A playback's own settings (Brio's <c>CutsceneCameraSettings</c>): the scale and offset on the keyframes' positions, loop, and the FoV from the file.</summary>
internal readonly record struct CutsceneSettings(Vector3 Scale, Vector3 Offset, bool Loop, bool FoV)
{
    public static readonly CutsceneSettings Default = new(Vector3.One, Vector3.Zero, false, true);

    public bool Finite => CameraMaths.Finite(Scale) && CameraMaths.Finite(Offset);
}

/// <summary>Where the keyframes' space sits in the world: the base actor's drawn position and turn when playback began.</summary>
internal readonly record struct CutsceneBase(Vector3 Position, Quaternion Rotation)
{
    public bool Finite => CameraMaths.Finite(Position) && float.IsFinite(Rotation.X) && float.IsFinite(Rotation.Y) && float.IsFinite(Rotation.Z) &&
                          float.IsFinite(Rotation.W) && Rotation.LengthSquared() > 1e-12f;
}

/// <summary>
/// The cutscene camera's sampler (Brio's <c>Game/Cutscene/CutsceneManager.cs</c>, <c>UpdateCamera</c>, GPL-3.0): the keyframes at a time, the
/// position and FoV blended straight and the rotation by slerp (Brio blends the quaternions straight, <c>Quaternion.Lerp</c>), the time wrapped
/// for a loop or held at the ends, the scale and offset put on the position, then the base actor's turn and position (Brio's order), and the
/// view matrix. No game access: the offline tests compile this file.
/// </summary>
internal static class CutsceneMaths
{
    /// <summary>Keyframes a second.</summary>
    public const double FrameRate = 30;

    /// <summary>
    /// Whether a keyframe's rotation is the camera's own turn (true: the view is its inverse, as Brio builds it) or already the view's (false).
    /// Open check 11 of the P5 map; flipped here alone. True, as Brio reads it and as the sample file bears out: its keyframe 229 has no turn and
    /// sits 0.23 m in front of the actor at head height, and a camera turned by it looks along -Z, back at the actor's face.
    /// </summary>
    public static readonly bool RotationIsCamera = true;

    /// <summary>A time inside the path: wrapped into 0 to the duration for a loop, else held at its ends.</summary>
    public static double Wrap(double time, double duration, bool loop)
    {
        if (!double.IsFinite(time) || duration <= 0)
            return 0;
        if (!loop)
            return Math.Clamp(time, 0, duration);
        var wrapped = time % duration;
        return wrapped < 0 ? wrapped + duration : wrapped;
    }

    /// <summary>
    /// The keyframe at or before <paramref name="time"/> and how far toward the next one (0 to 1); on a keyframe's own time that keyframe and 0,
    /// and the last one and 0 from the duration on.
    /// </summary>
    public static (int Index, float Blend) Frame(CutscenePath path, double time)
    {
        var last = path.Keys.Count - 1;
        if (!(time > 0) || last == 0)
            return (0, 0);
        var frame = time * FrameRate;
        var index = (int)Math.Min(Math.Floor(frame), last);
        var blend = frame - index;
        // A time a rounding short of a keyframe is that keyframe.
        if (1 - blend < 1e-6)
        {
            index++;
            blend = 0;
        }
        if (blend < 1e-6 || index >= last)
            return (Math.Min(index, last), 0);
        return (index, (float)blend);
    }

    /// <summary>The keyframes blended at <paramref name="time"/> (inside the path): a keyframe's own time gives it exactly.</summary>
    public static CutsceneKey Sample(CutscenePath path, double time)
    {
        var (index, blend) = Frame(path, time);
        var from = path.Keys[index];
        if (blend == 0)
            return from;
        var to = path.Keys[index + 1];
        // System.Numerics' slerp takes the shorter way round (it flips the second quaternion when their dot is negative).
        return new CutsceneKey(Vector3.Lerp(from.Position, to.Position, blend), Quaternion.Normalize(Quaternion.Slerp(from.Rotation, to.Rotation, blend)),
            from.FoV + (to.FoV - from.FoV) * blend);
    }

    /// <summary>
    /// Where the camera is in the world for <paramref name="key"/>: its position scaled, then offset (in the base actor's axes), turned by the base
    /// actor's turn and moved to its position; its turn the base's after the keyframe's (Brio's <c>BaseRotation * rawRotation</c>).
    /// </summary>
    public static (Vector3 Position, Quaternion Rotation) Place(CutsceneKey key, CutsceneSettings settings, CutsceneBase origin)
    {
        var local = key.Position * settings.Scale + settings.Offset;
        var turn = RotationIsCamera ? key.Rotation : Quaternion.Conjugate(key.Rotation);
        return (origin.Position + Vector3.Transform(local, origin.Rotation), Quaternion.Normalize(origin.Rotation * turn));
    }

    /// <summary>
    /// The view matrix of a camera at <paramref name="position"/> turned by <paramref name="rotation"/> (looking along its -Z, System.Numerics'
    /// row vectors as the game's scene camera keeps them): the move to the camera, then its turn undone. Brio's <c>basePositionMatrix *
    /// (localTranslationMatrix * invertedLocalRotationMatrix)</c>, with the inverse of the unit turn as its conjugate.
    /// </summary>
    public static Matrix4x4 View(Vector3 position, Quaternion rotation) =>
        Matrix4x4.CreateTranslation(-position) * Matrix4x4.CreateFromQuaternion(Quaternion.Conjugate(rotation));

    /// <summary>The view for <paramref name="key"/> placed by <paramref name="settings"/> and <paramref name="origin"/>.</summary>
    public static Matrix4x4 View(CutsceneKey key, CutsceneSettings settings, CutsceneBase origin)
    {
        var (position, rotation) = Place(key, settings, origin);
        return View(position, rotation);
    }

    /// <summary>Whether every cell is finite: a keyframe's finite position can still overflow once scaled and turned.</summary>
    public static bool Finite(Matrix4x4 view)
    {
        for (var row = 0; row < 4; row++)
            for (var column = 0; column < 4; column++)
                if (!float.IsFinite(view[row, column]))
                    return false;
        return true;
    }

    /// <summary>
    /// The camera's FoV offset (its <c>Zoom</c>, added to its own <c>FoV</c>, P5.2's path) that shows a keyframe's whole <paramref name="fov"/>.
    /// Open check 5: whether the game's render FoV is the camera's FoV plus <c>Zoom</c>. Brio writes the keyframe's FoV into <c>Zoom</c> as it is
    /// and replaces the projection's FoV argument in a hook; that hook isn't made here.
    /// </summary>
    public static float Zoom(float fov, float cameraFoV) => fov - cameraFoV;
}

/// <summary>One frame of a playing cutscene as the scene view hook writes it: the view matrix, and the time it was sampled at.</summary>
internal sealed record CutsceneFrame(Matrix4x4 View, double Time);

/// <summary>
/// The view a playing cutscene hands the scene view hook: the latest frame, swapped whole (the hook may run on another thread than the tick
/// that samples it), and how many times the hook wrote one. One per playback.
/// </summary>
internal sealed class CutsceneView
{
    private volatile CutsceneFrame? frame;
    private long writes;

    /// <summary>The latest frame, or null before the first.</summary>
    public CutsceneFrame? Frame => frame;

    /// <summary>The scene view hook's writes of a frame.</summary>
    public long Writes => Interlocked.Read(ref writes);

    public void Publish(CutsceneFrame next) => frame = next;

    /// <summary>The scene view hook wrote the frame. Any thread.</summary>
    public void Wrote() => Interlocked.Increment(ref writes);
}
