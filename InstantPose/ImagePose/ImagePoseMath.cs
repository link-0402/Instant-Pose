using System.Numerics;
using InstantPose.Posing;

namespace InstantPose.ImagePose;

/// <summary>A person's box in an image, in pixels: left, top, right and bottom edges.</summary>
internal readonly record struct PersonBox(double X1, double Y1, double X2, double Y2)
{
    /// <summary>The whole image as the box: enough when the character fills the picture.</summary>
    public static PersonBox Whole(int width, int height) => new(0, 0, width, height);
}

/// <summary>
/// A box the user drew around one person of a picture: its centre as fractions of the unturned picture's sides, so it stays on the person
/// when the picture turns, and its width and height, upright as the picture shows, as fractions of the picture's longer side.
/// </summary>
internal readonly record struct PictureArea(Vector2 Centre, Vector2 Size);

/// <summary>The square of the image the network sees, in whole pixels; it may reach outside the image, which reads as black.</summary>
internal readonly record struct ImageCrop(int X1, int Y1, int X2, int Y2)
{
    public int Width => X2 - X1;

    public int Height => Y2 - Y1;
}

/// <summary>
/// A picture of <see cref="Width"/> x <see cref="Height"/> pixels as the reference window shows it: turned clockwise on screen (y down) by
/// <see cref="Degrees"/> about its centre, as <c>ReferenceView.Corners</c> turns it. The picture shown is the turned one's bounding box
/// (a quarter turn swaps the sides exactly; another angle adds black corners), pixel centres turning about ((w - 1) / 2, (h - 1) / 2).
/// </summary>
internal readonly record struct PictureView(int Width, int Height, float Degrees = 0)
{
    private double Radians => Degrees * Math.PI / 180;

    /// <summary>Whether the picture is turned at all; an unturned one is sampled exactly as before.</summary>
    public bool Turned => Degrees % 360 != 0;

    // The turn's sine and cosine, exact for quarter turns, so a quarter turn reads the same pixels as the turned picture.
    private (double Sin, double Cos) Turn => (((Degrees % 360) + 360) % 360) switch
    {
        0 => (0, 1),
        90 => (1, 0),
        180 => (0, -1),
        270 => (-1, 0),
        _ => Math.SinCos(Radians),
    };

    /// <summary>The shown picture's width: the turned picture's bounding box.</summary>
    public double ShownWidth => Math.Abs(Width * Turn.Cos) + Math.Abs(Height * Turn.Sin);

    public double ShownHeight => Math.Abs(Width * Turn.Sin) + Math.Abs(Height * Turn.Cos);

    /// <summary>The whole shown picture as the person's box.</summary>
    public PersonBox Whole => new(0, 0, ShownWidth, ShownHeight);

    /// <summary>A point of the shown picture, in pixels, in the unturned picture's pixels.</summary>
    public (double X, double Y) ToSource(double x, double y)
    {
        var (sin, cos) = Turn;
        double dx = x - (ShownWidth - 1) / 2, dy = y - (ShownHeight - 1) / 2;
        return (dx * cos + dy * sin + (Width - 1) / 2.0, -dx * sin + dy * cos + (Height - 1) / 2.0);
    }

    /// <summary>The area between two opposite corners given in the shown picture's pixels, cut to the shown picture; null when nothing is left.</summary>
    public PictureArea? Area(double x1, double y1, double x2, double y2)
    {
        var (left, right) = (Math.Clamp(Math.Min(x1, x2), 0, ShownWidth), Math.Clamp(Math.Max(x1, x2), 0, ShownWidth));
        var (top, bottom) = (Math.Clamp(Math.Min(y1, y2), 0, ShownHeight), Math.Clamp(Math.Max(y1, y2), 0, ShownHeight));
        if (!(right > left && bottom > top))
            return null;
        // ToSource takes pixel centres, half a pixel off the edges the corners are measured from.
        var (x, y) = ToSource((left + right) / 2 - 0.5, (top + bottom) / 2 - 0.5);
        double longer = Math.Max(Width, Height);
        return new PictureArea(new Vector2((float)((x + 0.5) / Width), (float)((y + 0.5) / Height)),
            new Vector2((float)((right - left) / longer), (float)((bottom - top) / longer)));
    }

    /// <summary><paramref name="area"/> as a box in the shown picture's pixels; a turn since it was drawn may put a side of it outside the picture.</summary>
    public PersonBox Box(PictureArea area)
    {
        var (sin, cos) = Turn;
        double dx = (area.Centre.X - 0.5) * Width, dy = (area.Centre.Y - 0.5) * Height;
        double x = dx * cos - dy * sin + ShownWidth / 2, y = dx * sin + dy * cos + ShownHeight / 2;
        double longer = Math.Max(Width, Height);
        double halfWidth = area.Size.X * longer / 2, halfHeight = area.Size.Y * longer / 2;
        return new PersonBox(x - halfWidth, y - halfHeight, x + halfWidth, y + halfHeight);
    }
}

/// <summary>
/// InstantHMR's preprocessing and the reading of its keypoints, ported from InstantHMR's <c>instanthmr/inference.py</c> (<c>_crop</c>,
/// <c>_normalise</c>) as the validated Python reference runs it: the crop square of 1.2 times the box's larger side about its centre, one
/// bilinear warp to 288 x 288 with black outside the image, ImageNet's mean and spread, NCHW; the camera condition from the box and a
/// focal length of 1.05 image diagonals; the MHR70 keypoints turned into <see cref="BodyJoint"/>s for <see cref="JointPose"/>. Pure; the
/// offline tests compile this file.
/// </summary>
internal static class ImagePoseMath
{
    /// <summary>The network's input side, in pixels.</summary>
    public const int Side = 288;

    /// <summary>The MHR70 keypoints the graphs give.</summary>
    public const int Keypoints = 70;

    private static readonly float[] Mean = [0.485f, 0.456f, 0.406f];
    private static readonly float[] Spread = [0.229f, 0.224f, 0.225f];

    /// <summary>The crop around <paramref name="box"/>: a square 1.2 times its larger side about its centre, its edges rounded outward.</summary>
    public static ImageCrop Crop(PersonBox box)
    {
        var (cx, cy, size) = Centre(box);
        var side = size * 1.2;
        return new ImageCrop((int)Math.Floor(cx - side / 2), (int)Math.Floor(cy - side / 2),
            (int)Math.Ceiling(cx - side / 2 + side), (int)Math.Ceiling(cy - side / 2 + side));
    }

    /// <summary>The network's <c>cliff_cond</c>: the box centre's angles from the image centre and its size, over a focal length of 1.05 diagonals.</summary>
    public static float[] Cliff(PersonBox box, double width, double height)
    {
        var (cx, cy, size) = Centre(box);
        var focal = 1.05 * Math.Sqrt((double)width * width + (double)height * height);
        return [(float)Math.Atan((cx - width / 2.0) / focal), (float)Math.Atan((cy - height / 2.0) / focal), (float)(size / focal)];
    }

    private static (double X, double Y, double Size) Centre(PersonBox box) =>
        ((box.X1 + box.X2) / 2, (box.Y1 + box.Y2) / 2, Math.Max(box.X2 - box.X1, box.Y2 - box.Y1));

    /// <summary>
    /// The network's <c>image</c> input, 3 x 288 x 288 floats (R, G, B planes): <paramref name="crop"/> of <paramref name="rgba"/>
    /// (<paramref name="width"/> x <paramref name="height"/>, 4 bytes a pixel, rows top first, alpha ignored) warped to 288 x 288 as
    /// OpenCV's inverse-mapped affine warp samples it (pixel centres matched, bilinear, black outside the image), each value rounded
    /// to a byte as the warp's output is, then scaled to 0..1 and normalised. With <paramref name="degrees"/> the crop is of the picture as
    /// shown turned (<see cref="PictureView"/>): the turn folds into the same warp, each sample read from the unturned picture.
    /// </summary>
    public static float[] Tensor(ReadOnlySpan<byte> rgba, int width, int height, ImageCrop crop, float degrees = 0)
    {
        if (width <= 0 || height <= 0 || rgba.Length < width * height * 4)
            throw new ArgumentException("The picture's bytes don't match its size.");
        const int plane = Side * Side;
        var tensor = new float[3 * plane];
        var view = new PictureView(width, height, degrees);
        var turned = view.Turned;
        double scaleX = (double)crop.Width / Side, scaleY = (double)crop.Height / Side;
        double offsetX = crop.X1 + 0.5 * scaleX - 0.5, offsetY = crop.Y1 + 0.5 * scaleY - 0.5;
        Span<float> mixed = stackalloc float[3];
        for (var y = 0; y < Side; y++)
        {
            var sy = scaleY * y + offsetY;
            var y0 = (int)Math.Floor(sy);
            var fy = (float)(sy - y0);
            for (var x = 0; x < Side; x++)
            {
                var sx = scaleX * x + offsetX;
                var x0 = (int)Math.Floor(sx);
                var fx = (float)(sx - x0);
                if (turned)
                {
                    var (tx, ty) = view.ToSource(sx, sy);
                    (x0, y0) = ((int)Math.Floor(tx), (int)Math.Floor(ty));
                    (fx, fy) = ((float)(tx - x0), (float)(ty - y0));
                }
                mixed.Clear();
                // The four neighbours; one outside the image adds black.
                Add(rgba, width, height, x0, y0, (1 - fx) * (1 - fy), mixed);
                Add(rgba, width, height, x0 + 1, y0, fx * (1 - fy), mixed);
                Add(rgba, width, height, x0, y0 + 1, (1 - fx) * fy, mixed);
                Add(rgba, width, height, x0 + 1, y0 + 1, fx * fy, mixed);
                var at = y * Side + x;
                for (var c = 0; c < 3; c++)
                {
                    var value = Math.Clamp(MathF.Round(mixed[c]), 0, 255);
                    tensor[c * plane + at] = (value / 255f - Mean[c]) / Spread[c];
                }
            }
        }
        return tensor;
    }

    private static void Add(ReadOnlySpan<byte> rgba, int width, int height, int x, int y, float weight, Span<float> mixed)
    {
        if ((uint)x >= (uint)width || (uint)y >= (uint)height || weight == 0)
            return;
        var at = (y * width + x) * 4;
        for (var c = 0; c < 3; c++)
            mixed[c] += weight * rgba[at + c];
    }

    /// <summary>Keypoint <paramref name="index"/> of the network's <c>joints_2d</c> (70 x 2, -1..1 over the crop) in image pixels.</summary>
    public static Vector2 Pixel(ReadOnlySpan<float> joints2d, int index, ImageCrop crop) =>
        new((joints2d[index * 2] + 1f) * 0.5f * crop.Width + crop.X1, (joints2d[index * 2 + 1] + 1f) * 0.5f * crop.Height + crop.Y1);

    // MHR70: 0 nose, 3/4 ears, 5/6 shoulders, 7/8 elbows, 9/10 hips, 11/12 knees, 13/14 ankles, 15/18 big toe tips, 17/20 heels,
    // 41/62 wrists (right, left), 28/49 index knuckles, 40/61 pinky knuckles (each finger's third joint); left first in each pair.
    private static readonly (BodyJoint Joint, int Index)[] Map =
    [
        (BodyJoint.Nose, 0), (BodyJoint.LeftEar, 3), (BodyJoint.RightEar, 4),
        (BodyJoint.LeftShoulder, 5), (BodyJoint.RightShoulder, 6), (BodyJoint.LeftElbow, 7), (BodyJoint.RightElbow, 8),
        (BodyJoint.LeftWrist, 62), (BodyJoint.RightWrist, 41), (BodyJoint.LeftIndex, 49), (BodyJoint.RightIndex, 28),
        (BodyJoint.LeftPinky, 61), (BodyJoint.RightPinky, 40),
        (BodyJoint.LeftHip, 9), (BodyJoint.RightHip, 10), (BodyJoint.LeftKnee, 11), (BodyJoint.RightKnee, 12),
        (BodyJoint.LeftAnkle, 13), (BodyJoint.RightAnkle, 14), (BodyJoint.LeftHeel, 17), (BodyJoint.RightHeel, 20),
        (BodyJoint.LeftToe, 15), (BodyJoint.RightToe, 18),
    ];

    /// <summary>The MHR70 index <paramref name="joint"/> is read from.</summary>
    public static int IndexOf(BodyJoint joint) => Array.Find(Map, pair => pair.Joint == joint).Index;

    /// <summary>
    /// The body joints from the body graph's <c>joints_3d</c> (70 x 3, camera axes x right, y down, z forward) in <see cref="JointPose"/>'s
    /// frame (x right, y up, z toward the camera: x, -y, -z). Trunk, head, arm and leg joints are always seen. A hand's index and pinky are
    /// seen only when its wrist and both knuckles lie inside the image and the crop in 2D (<paramref name="joints2d"/> over
    /// <paramref name="crop"/>, which holds a whole image but not all of one with a box drawn): outside them the model guesses the hand.
    /// Heels and toes are never seen, so <see cref="JointPose"/> leaves the feet at their rest. With
    /// <paramref name="degrees"/> the crop is of the picture shown turned (<see cref="PictureView"/>), and each keypoint is turned back to the
    /// unturned picture for the test, so a black corner of a turned picture doesn't count as inside.
    /// </summary>
    public static Dictionary<BodyJoint, JointSample> Joints(ReadOnlySpan<float> joints3d, ReadOnlySpan<float> joints2d, ImageCrop crop, int width, int height,
        float degrees = 0)
    {
        if (joints3d.Length < Keypoints * 3 || joints2d.Length < Keypoints * 2)
            throw new ArgumentException("The keypoints are fewer than MHR70's.");
        var view = new PictureView(width, height, degrees);
        var inside = new bool[Keypoints];
        for (var k = 0; k < Keypoints; k++)
        {
            var pixel = Pixel(joints2d, k, crop);
            var (x, y) = view.Turned ? view.ToSource(pixel.X, pixel.Y) : (pixel.X, pixel.Y);
            inside[k] = x >= 0 && x < width && y >= 0 && y < height &&
                        pixel.X >= crop.X1 && pixel.X < crop.X2 && pixel.Y >= crop.Y1 && pixel.Y < crop.Y2;
        }
        bool Inside(params BodyJoint[] joints) => joints.All(joint => inside[IndexOf(joint)]);
        var leftHand = Inside(BodyJoint.LeftWrist, BodyJoint.LeftIndex, BodyJoint.LeftPinky);
        var rightHand = Inside(BodyJoint.RightWrist, BodyJoint.RightIndex, BodyJoint.RightPinky);

        var result = new Dictionary<BodyJoint, JointSample>();
        foreach (var (joint, index) in Map)
        {
            var seen = joint switch
            {
                BodyJoint.LeftIndex or BodyJoint.LeftPinky => leftHand,
                BodyJoint.RightIndex or BodyJoint.RightPinky => rightHand,
                // Never seen: on the pose packs a foot left at its rest angle to the shin beat the model's foot, in frame and out (26/23 against 31/29 degrees).
                BodyJoint.LeftHeel or BodyJoint.LeftToe or BodyJoint.RightHeel or BodyJoint.RightToe => false,
                _ => true,
            };
            var at = new Vector3(joints3d[index * 3], -joints3d[index * 3 + 1], -joints3d[index * 3 + 2]);
            result[joint] = new JointSample(at, seen ? 1 : 0);
        }
        return result;
    }

    // DXGI formats of 8 bits a channel: R8G8B8A8 (UNORM, SRGB) and B8G8R8A8 / B8G8R8X8 (UNORM, SRGB).
    private const int Rgba8 = 28, Rgba8Srgb = 29, Bgra8 = 87, Bgrx8 = 88, Bgra8Srgb = 91, Bgrx8Srgb = 93;

    /// <summary>The DXGI format a picture is read back in, converted by the GPU: R8G8B8A8_UNORM.</summary>
    public const int ReadbackFormat = Rgba8;

    /// <summary>The longest side a picture is read back at: the network sees 288 x 288, so more only costs the copy.</summary>
    public const int ReadbackSide = 1024;

    /// <summary>With a small box drawn, the picture is read back larger, so the box's larger side has this many pixels, up to <see cref="ReadbackMost"/> for the picture.</summary>
    public const int ReadbackAreaSide = 512, ReadbackMost = 4096;

    /// <summary>
    /// The size a <paramref name="width"/> x <paramref name="height"/> picture is read back at: as it is when its longest side is at most
    /// <see cref="ReadbackSide"/> (more for a small <paramref name="area"/>, see <see cref="ReadbackAreaSide"/>), else scaled down to it, each
    /// side rounded (never cropped), so its proportions hold within half a pixel.
    /// </summary>
    public static (int Width, int Height) ReadbackSize(int width, int height, PictureArea? area = null)
    {
        var longest = Math.Max(width, height);
        var most = area is { } marked
            ? Math.Clamp(ReadbackAreaSide / Math.Max(marked.Size.X, marked.Size.Y), ReadbackSide, ReadbackMost)
            : ReadbackSide;
        if (longest <= most)
            return (width, height);
        var scale = (double)most / longest;
        return (Math.Max(1, (int)Math.Round(width * scale)), Math.Max(1, (int)Math.Round(height * scale)));
    }

    /// <summary>Whether <see cref="Rgba"/> reads pixels of the DXGI format <paramref name="dxgiFormat"/>.</summary>
    public static bool Readable(int dxgiFormat) => dxgiFormat is Rgba8 or Rgba8Srgb or Bgra8 or Bgrx8 or Bgra8Srgb or Bgrx8Srgb;

    /// <summary>The mean byte of each channel of tight RGBA (R, G, B, A): the readback check compares them with the fixture picture's.</summary>
    public static double[] Means(ReadOnlySpan<byte> rgba)
    {
        var sums = new long[4];
        for (var at = 0; at + 3 < rgba.Length; at += 4)
            for (var c = 0; c < 4; c++)
                sums[c] += rgba[at + c];
        var pixels = Math.Max(1, rgba.Length / 4);
        return [.. sums.Select(sum => (double)sum / pixels)];
    }

    /// <summary>
    /// A texture's pixels read back (<paramref name="raw"/>, rows <paramref name="pitch"/> bytes apart, in <paramref name="dxgiFormat"/>) as
    /// tight RGBA, 4 bytes a pixel, rows top first: the padding at each row's end dropped, blue and red swapped for a BGRA format.
    /// </summary>
    public static byte[] Rgba(ReadOnlySpan<byte> raw, int width, int height, int pitch, int dxgiFormat)
    {
        if (!Readable(dxgiFormat))
            throw new InvalidDataException($"The picture's pixel format ({dxgiFormat}) can't be read.");
        if (width <= 0 || height <= 0 || pitch < width * 4 || raw.Length < (long)pitch * (height - 1) + width * 4)
            throw new ArgumentException("The picture's pixels don't match its size.");
        var swap = dxgiFormat is not (Rgba8 or Rgba8Srgb);
        var rgba = new byte[width * height * 4];
        for (var y = 0; y < height; y++)
        {
            var row = raw.Slice(y * pitch, width * 4);
            var into = rgba.AsSpan(y * width * 4, width * 4);
            row.CopyTo(into);
            if (!swap)
                continue;
            for (var at = 0; at < into.Length; at += 4)
                (into[at], into[at + 2]) = (into[at + 2], into[at]);
        }
        return rgba;
    }
}
