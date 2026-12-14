"""Parity fixture for Instant Pose's pose from picture (InstantPose.Tests/Data/ImagePoseFixture.json) and its picture (ImagePoseWide.png).

usage: python make_imagepose_fixture.py <modelsDir> <out.json> [--bones <bones.json>]
modelsDir holds instanthmr-medium.onnx and mhr-body.onnx (huggingface.co/momolesang/InstantHMR, the revision ImagePoseModels.cs pins).
The committed fixture was made with Python 3.14.7, onnxruntime 1.32.0, opencv-python 5.1.0 and numpy 2.5.3.

Runs instant() (the validated Python reference of InstantHMR's inference.py) on synthetic images only. Each image comes from an integer
formula that the C# tests repeat byte for byte (pattern() below, checked by a checksum). The graphs' inputs and outputs are recorded by
wrapping the sessions, so instant() itself is unchanged. Stored: sample values of the image tensor at fixed positions and its per-channel
means, cliff_cond, the crop, the network's outputs and the body graph's joints; no model.

The wide image is also written beside the fixture as ImagePoseWide.png (RGB, 8 bits, every row filtered Sub, no colour chunk), checked to
decode to exactly the pattern's bytes, for the in-game readback check; the fixture's "picture" holds its RGBA byte means per channel and,
with --bones, the bones Instant Pose's whole chain writes for it. Those come from the C# side: run the test program first,
`InstantPose.Tests.exe imagepose-bones <modelsDir> <bones.json>`, then this script with --bones <bones.json>.
"""
import sys, os, json, math, time, struct, zlib
import numpy as np
import cv2 as cv
import onnxruntime as ort

# ---- Copied verbatim from the reference (run_models.py) ----
MEAN, STD = np.array([0.485, 0.456, 0.406], np.float32), np.array([0.229, 0.224, 0.225], np.float32)


def instant(network, body, image_bgr, box):
    """InstantHMR network graph + MHR body graph, preprocessing as instanthmr/inference.py (_crop, _normalise)."""
    rgb = cv.cvtColor(image_bgr, cv.COLOR_BGR2RGB)
    h, w = rgb.shape[:2]
    focal = 1.05 * math.hypot(h, w)
    x1, y1, x2, y2 = [float(v) for v in box]
    cx, cy, size = (x1 + x2) / 2, (y1 + y2) / 2, max(x2 - x1, y2 - y1)
    cliff = np.array([[math.atan((cx - w / 2) / focal), math.atan((cy - h / 2) / focal), size / focal]], np.float32)
    side = size * 1.2
    ix1, iy1 = math.floor(cx - side / 2), math.floor(cy - side / 2)
    ix2, iy2 = math.ceil(cx - side / 2 + side), math.ceil(cy - side / 2 + side)
    s = 288
    sx, sy = (ix2 - ix1) / s, (iy2 - iy1) / s
    m = np.array([[sx, 0, ix1 + 0.5 * sx - 0.5], [0, sy, iy1 + 0.5 * sy - 0.5]], np.float64)
    crop = cv.warpAffine(rgb, m, (s, s), flags=cv.INTER_LINEAR | cv.WARP_INVERSE_MAP, borderMode=cv.BORDER_CONSTANT, borderValue=(0, 0, 0))
    image = np.ascontiguousarray(((crop.astype(np.float32) / 255.0 - MEAN) / STD).transpose(2, 0, 1))[None]
    mhr, shape, cam, joints_2d = network.run(["mhr_params", "shape_params", "cam_trans", "joints_2d"], {"image": image, "cliff_cond": cliff})
    joints_3d = body.run(["joints_3d"], {"mhr_params": mhr, "shape_params": shape})[0][0]
    pixels = (joints_2d[0] + 1.0) * 0.5 * np.array([ix2 - ix1, iy2 - iy1], np.float32) + np.array([ix1, iy1], np.float32)
    return joints_3d.astype(np.float64), pixels.astype(np.float64), mhr[0], shape[0]
# ---- End of the copy ----


class Recorded:
    """A session whose last run's feeds and outputs are kept."""
    def __init__(self, session):
        self.session, self.feeds, self.outputs, self.ms = session, None, None, 0.0

    def run(self, names, feeds):
        start = time.perf_counter()
        self.outputs = self.session.run(names, feeds)
        self.ms = (time.perf_counter() - start) * 1000
        self.feeds = feeds
        return self.outputs


def pattern(width, height, seed):
    """RGB, height x width x 3: per channel a triangle wave of an integer line through x and y, with a slow x*y term."""
    y, x = np.mgrid[0:height, 0:width].astype(np.int64)
    channels = []
    for a, b, c in ((3, 2, 17), (1, 5, 101), (7, 3, 211)):
        t = (a * x + b * y + c + seed * 37 + (x * y) // 64) % 512
        channels.append(np.where(t < 256, t, 511 - t))
    return np.stack(channels, axis=-1).astype(np.uint8)


def checksum(rgb):
    flat = rgb.reshape(-1).astype(np.int64)
    return int((flat * (np.arange(flat.size, dtype=np.int64) % 251 + 1)).sum() % (1 << 32))


def positions(count, total):
    """Fixed sample positions in the 3 x 288 x 288 tensor, from a small LCG."""
    state, result = 12345, []
    for _ in range(count):
        state = (state * 1103515245 + 12345) % (1 << 31)
        result.append(state % total)
    return result


def short(values):
    """float32 values written with 9 significant digits, enough to read each back exactly."""
    return [float(f"{float(v):.9g}") for v in np.asarray(values, np.float32).reshape(-1)]


def png(rgb):
    """rgb as a PNG: 8-bit RGB, no interlace, every row filtered Sub, one IDAT, no colour chunk (gamma, sRGB, ICC)."""
    height, width, _ = rgb.shape
    rows = bytearray()
    for y in range(height):
        row = rgb[y].reshape(-1).astype(np.int16)
        sub = row.copy()
        sub[3:] = (row[3:] - row[:-3]) % 256
        rows += b"\x01" + sub.astype(np.uint8).tobytes()

    def chunk(kind, data):
        return struct.pack(">I", len(data)) + kind + data + struct.pack(">I", zlib.crc32(kind + data) & 0xFFFFFFFF)

    return (b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", struct.pack(">IIBBBBB", width, height, 8, 2, 0, 0, 0)) +
            chunk(b"IDAT", zlib.compress(bytes(rows), 9)) + chunk(b"IEND", b""))


def main():
    args = sys.argv[1:]
    bones_path = None
    if "--bones" in args:
        at = args.index("--bones")
        bones_path = args[at + 1]
        del args[at:at + 2]
    if len(args) != 2:
        sys.exit(__doc__)
    models, out = args
    providers = ["CPUExecutionProvider"]
    network = Recorded(ort.InferenceSession(os.path.join(models, "instanthmr-medium.onnx"), providers=providers))
    body = Recorded(ort.InferenceSession(os.path.join(models, "mhr-body.onnx"), providers=providers))
    cases = [("wide", 640, 360, 1, None), ("tall", 300, 520, 2, None), ("offcentre", 500, 400, 3, [380.0, 250.0, 620.0, 520.0])]
    samples = positions(400, 3 * 288 * 288)
    images = []
    for name, width, height, seed, box in cases:
        rgb = pattern(width, height, seed)
        box = box or [0.0, 0.0, float(width), float(height)]
        # instant() takes BGR, as OpenCV reads files.
        start = time.perf_counter()
        joints_3d, pixels, mhr, shape = instant(network, body, cv.cvtColor(rgb, cv.COLOR_RGB2BGR), box)
        total_ms = (time.perf_counter() - start) * 1000
        tensor = network.feeds["image"][0]
        cliff = network.feeds["cliff_cond"][0]
        _, _, cam, joints_2d = network.outputs
        x1, y1, x2, y2 = box
        cx, cy, size = (x1 + x2) / 2, (y1 + y2) / 2, max(x2 - x1, y2 - y1)
        side = size * 1.2
        crop = [math.floor(cx - side / 2), math.floor(cy - side / 2), math.ceil(cx - side / 2 + side), math.ceil(cy - side / 2 + side)]
        flat = tensor.reshape(-1)
        images.append({
            "name": name, "width": width, "height": height, "seed": seed, "checksum": checksum(rgb), "box": box, "crop": crop,
            "cliff": short(cliff),
            "means": [float(tensor[c].astype(np.float64).mean()) for c in range(3)],
            "samples": samples, "values": short(flat[samples]),
            "camTrans": short(cam[0]), "joints2d": short(joints_2d[0]), "pixels": short(pixels), "joints3d": short(joints_3d),
            "pythonMs": round(total_ms, 2), "networkMs": round(network.ms, 2), "bodyMs": round(body.ms, 2),
        })
        if name == "wide":
            fixed = {"mhr": short(mhr), "shape": short(shape), "joints3d": short(joints_3d)}
            wide = rgb
        print(f"{name}: {total_ms:.1f} ms (network {network.ms:.1f}, body {body.ms:.1f})", flush=True)

    # The wide image as a PNG for the in-game readback check, decoded again by OpenCV: exactly the pattern's bytes.
    picture_file = "ImagePoseWide.png"
    data = png(wide)
    decoded = cv.imdecode(np.frombuffer(data, np.uint8), cv.IMREAD_UNCHANGED)
    if decoded is None or decoded.shape != wide.shape or not np.array_equal(cv.cvtColor(decoded, cv.COLOR_BGR2RGB), wide):
        sys.exit("The PNG doesn't decode to the pattern's bytes.")
    with open(os.path.join(os.path.dirname(os.path.abspath(out)), picture_file), "wb") as handle:
        handle.write(data)
    rgba = np.concatenate([wide, np.full(wide.shape[:2] + (1,), 255, np.uint8)], axis=-1)
    picture = {"file": picture_file, "name": "wide", "width": int(wide.shape[1]), "height": int(wide.shape[0]), "seed": 1,
               "means": [float(rgba[..., c].astype(np.float64).mean()) for c in range(4)]}
    if bones_path:
        with open(bones_path, encoding="utf-8") as handle:
            picture["bones"] = json.load(handle)["bones"]

    fixture = {
        "about": "Instant Pose image pose parity: synthetic images through instant() (scripts/make_imagepose_fixture.py), "
                 "InstantHMR medium + MHR body graphs.",
        "versions": {"onnxruntime": ort.__version__, "opencv": cv.__version__, "numpy": np.__version__},
        "pattern": "per channel (a, b, c) = (3, 2, 17), (1, 5, 101), (7, 3, 211): t = (a*x + b*y + c + seed*37 + (x*y) div 64) mod 512, "
                   "value = t < 256 ? t : 511 - t; checksum = sum of RGB bytes (row-major, R G B) times (index mod 251 + 1), mod 2^32",
        "body": fixed,
        "images": images,
        "picture": picture,
    }
    with open(out, "w", encoding="utf-8", newline="\n") as handle:
        json.dump(fixture, handle, separators=(",", ":"))
        handle.write("\n")
    print("written", out, "and", picture_file)


if __name__ == "__main__":
    main()
