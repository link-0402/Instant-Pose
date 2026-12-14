"""Build the bgparts calibration prop in a headless Blender and export it through export_bg.py.

  blender-run.ps1 -Script calib_prop.py -- --out <dir> [--save-blend <file.blend>] [--prefix ...] [--xivpy ...]
      [--texconv ...] [--normal-blue 128]

One model, ip_calib (origin on the ground under the middle of the L's base; layout in README), three materials:
- ip_calib_l: an L about 1 m wide and 1 m tall, the tall arm on the left as seen from the front (Blender -Y). Its
  colour atlas writes FRONT / LEFT / TOP (and BACK, RIGHT, BOTTOM, INNER) on the faces, each face its own background
  colour, and a big red arrow on the low top face pointing to the front. Its normal map holds a raised ring on the
  arm's front face (nothing in the colour map), to check normal-map handedness and the green direction.
- ip_calib_glow: a 0.3 m box with emission (g_EmissiveColor 2.0, 1.0, 0.2) and no texture detail.
- ip_calib_spec: a 0.3 m box whose _s texture has four quadrants: R only (top left), G only (top right), B only
  (bottom left), A only (bottom right), each 255 where set and 0 elsewhere; its colour map labels them R, G, B, A.
A variant 'red' of ip_calib_l (g_DiffuseColor 1.0, 0.2, 0.2) gives material/ip_calib_l_red.mtrl and
bgparts/ip_calib_red.mdl.
"""
import argparse
import os
import sys

import numpy as np
import bpy

sys.dont_write_bytecode = True  # no __pycache__ in the repo
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import export_bg  # noqa: E402

ATLAS_W, ATLAS_H, CELL = 2048, 1024, 512

GLYPHS = {
    "A": ".###.|#...#|#...#|#####|#...#|#...#|#...#", "B": "####.|#...#|#...#|####.|#...#|#...#|####.",
    "C": ".###.|#...#|#....|#....|#....|#...#|.###.", "E": "#####|#....|#....|####.|#....|#....|#####",
    "F": "#####|#....|#....|####.|#....|#....|#....", "G": ".###.|#...#|#....|#.###|#...#|#...#|.###.",
    "H": "#...#|#...#|#...#|#####|#...#|#...#|#...#", "I": ".###.|..#..|..#..|..#..|..#..|..#..|.###.",
    "K": "#...#|#..#.|#.#..|##...|#.#..|#..#.|#...#", "L": "#....|#....|#....|#....|#....|#....|#####",
    "M": "#...#|##.##|#.#.#|#.#.#|#...#|#...#|#...#", "N": "#...#|##..#|#.#.#|#..##|#...#|#...#|#...#",
    "O": ".###.|#...#|#...#|#...#|#...#|#...#|.###.", "P": "####.|#...#|#...#|####.|#....|#....|#....",
    "R": "####.|#...#|#...#|####.|#.#..|#..#.|#...#", "T": "#####|..#..|..#..|..#..|..#..|..#..|..#..",
}

# In-plane axes per outward normal: u to the right and v up as seen from outside (cross(u, v) = normal), so text drawn
# upright in the image reads upright and unmirrored on the face. Top faces: front (-Y) at the bottom of the image.
AXES = {(0, -1, 0): ((1, 0, 0), (0, 0, 1)), (0, 1, 0): ((-1, 0, 0), (0, 0, 1)),
        (-1, 0, 0): ((0, -1, 0), (0, 0, 1)), (1, 0, 0): ((0, 1, 0), (0, 0, 1)),
        (0, 0, 1): ((1, 0, 0), (0, 1, 0)), (0, 0, -1): ((1, 0, 0), (0, -1, 0))}

TEXT = (20, 20, 20)


def draw_text(img, text, x, y, height, colour=TEXT):
    """Upright text centred on pixel (x, y) of a top-down RGBA image, ``height`` pixels tall."""
    scale = height / 7.0
    width = (6 * len(text) - 1) * scale
    for i, ch in enumerate(text):
        rows = GLYPHS[ch].split("|")
        for r, row in enumerate(rows):
            for c, bit in enumerate(row):
                if bit == "#":
                    x0 = int(round(x - width / 2 + (6 * i + c) * scale))
                    y0 = int(round(y - height / 2 + r * scale))
                    img[y0:int(round(y0 + scale)), x0:int(round(x0 + scale)), :3] = colour


def fill_polygon(img, points, colour):
    """Fill a convex polygon given in pixel coordinates (any winding)."""
    pts = np.asarray(points, np.float64)
    ys, xs = np.mgrid[0:img.shape[0], 0:img.shape[1]] + 0.5
    inside_pos = np.ones(xs.shape, bool)
    inside_neg = np.ones(xs.shape, bool)
    for a, b in zip(pts, np.roll(pts, -1, axis=0)):
        side = (b[0] - a[0]) * (ys - a[1]) - (b[1] - a[1]) * (xs - a[0])
        inside_pos &= side >= 0
        inside_neg &= side <= 0
    img[inside_pos | inside_neg, :3] = colour


class Face:
    """A planar face mapped into one atlas cell, aspect kept: metric (u, v) on the face <-> atlas pixels / UVs."""

    def __init__(self, corners, normal, cell):
        self.u_axis, self.v_axis = (np.array(a, np.float64) for a in AXES[normal])
        uv = np.array([[np.dot(p, self.u_axis), np.dot(p, self.v_axis)] for p in corners])
        self.lo, self.hi = uv.min(0), uv.max(0)
        self.centre = (self.lo + self.hi) / 2
        self.scale = 0.9 * CELL / max(self.hi - self.lo)  # pixels per metre
        self.cell_x, self.cell_y = cell[0] * CELL + CELL / 2, cell[1] * CELL + CELL / 2

    def metric(self, p):
        return np.dot(p, self.u_axis), np.dot(p, self.v_axis)

    def px(self, u, v):
        return (self.cell_x + (u - self.centre[0]) * self.scale, self.cell_y - (v - self.centre[1]) * self.scale)

    def uv(self, p):
        x, y = self.px(*self.metric(p))
        return x / ATLAS_W, 1.0 - y / ATLAS_H

    def background(self, img, colour):
        x0, y0 = self.px(self.lo[0], self.hi[1])
        x1, y1 = self.px(self.hi[0], self.lo[1])
        img[int(y0) - 8:int(y1) + 8, int(x0) - 8:int(x1) + 8, :3] = colour  # bleed past the edges for the mips

    def text(self, img, text, u, v, height):
        x, y = self.px(u, v)
        draw_text(img, text, x, y, height * self.scale)


def make_image(name, rgba, non_color):
    height, width = rgba.shape[:2]
    image = bpy.data.images.new(name, width, height, alpha=True)
    image.colorspace_settings.name = "Non-Color" if non_color else "sRGB"
    image.pixels.foreach_set((rgba[::-1].astype(np.float32) / 255).ravel())
    image.pack()
    image.use_fake_user = True
    return image


def principled_material(name):
    mat = bpy.data.materials.new(name)
    if not mat.node_tree:  # Blender 5 gives new materials a node tree; older ones need use_nodes
        mat.use_nodes = True
    bsdf = next(n for n in mat.node_tree.nodes if n.type == "BSDF_PRINCIPLED")
    bsdf.inputs["Roughness"].default_value = 0.5
    bsdf.inputs["Specular IOR Level"].default_value = 0.5
    return mat, bsdf


def image_node(mat, image):
    node = mat.node_tree.nodes.new("ShaderNodeTexImage")
    node.image = image
    return node


def mesh_object(name, verts, faces, face_uvs, material_names):
    """``face_uvs[i]`` is a function from a vertex position to its UV on face i."""
    mesh = bpy.data.meshes.new(name)
    mesh.from_pydata([tuple(v) for v in verts], [], [tuple(f) for f in faces])
    uv_layer = mesh.uv_layers.new(name="UVMap")
    for poly in mesh.polygons:
        for li in poly.loop_indices:
            uv_layer.data[li].uv = face_uvs[poly.index](np.array(verts[mesh.loops[li].vertex_index], np.float64))
    obj = bpy.data.objects.new(name, mesh)
    bpy.context.scene.collection.objects.link(obj)
    for mname in material_names:
        obj.data.materials.append(bpy.data.materials[mname])
    return obj


def check_uv_orientation(obj):
    """Every face's UVs must be unmirrored: cross(dP/du, dP/dv) points along the face normal."""
    mesh = obj.data
    uv = mesh.uv_layers[0].data
    for poly in mesh.polygons:
        li = list(poly.loop_indices)[:3]
        p = [np.array(mesh.vertices[mesh.loops[i].vertex_index].co) for i in li]
        t = [np.array(uv[i].uv) for i in li]
        e1, e2, d1, d2 = p[1] - p[0], p[2] - p[0], t[1] - t[0], t[2] - t[0]
        det = d1[0] * d2[1] - d2[0] * d1[1]
        dpdu = (d2[1] * e1 - d1[1] * e2) / det
        dpdv = (d1[0] * e2 - d2[0] * e1) / det
        assert np.dot(np.cross(dpdu, dpdv), np.array(poly.normal)) > 0, "%s face %d is mirrored" % (obj.name, poly.index)


def build_l():
    profile = [(-0.5, 0.0), (0.5, 0.0), (0.5, 0.3), (-0.2, 0.3), (-0.2, 1.0), (-0.5, 1.0)]  # (x, z), CCW from the front
    depth = 0.25
    verts = [np.array((x, -depth, z)) for x, z in profile] + [np.array((x, depth, z)) for x, z in profile]
    faces = [list(range(6)), [11, 10, 9, 8, 7, 6]]
    faces += [[i, i + 6, (i + 1) % 6 + 6, (i + 1) % 6] for i in range(6)]
    # Faces in order: front, back, bottom, right, low top, inner side of the arm, arm top, left.
    names = ["front", "back", "bottom", "right", "top", "inner", "armtop", "left"]
    normals = [(0, -1, 0), (0, 1, 0), (0, 0, -1), (1, 0, 0), (0, 0, 1), (1, 0, 0), (0, 0, 1), (-1, 0, 0)]
    cells = {"front": (0, 0), "left": (1, 0), "top": (2, 0), "armtop": (3, 0),
             "back": (0, 1), "right": (1, 1), "bottom": (2, 1), "inner": (3, 1)}
    face = {n: Face([verts[i] for i in f], normals[k], cells[n]) for k, (n, f) in enumerate(zip(names, faces))}

    d = np.full((ATLAS_H, ATLAS_W, 4), 255, np.uint8)
    d[..., :3] = 128
    backgrounds = {"front": (170, 200, 240), "back": (190, 190, 190), "left": (170, 230, 170), "right": (240, 200, 160),
                   "top": (240, 235, 150), "armtop": (240, 235, 150), "bottom": (150, 150, 150), "inner": (230, 180, 220)}
    for n, f in face.items():
        f.background(d, backgrounds[n])
    face["front"].text(d, "FRONT", 0.15, 0.15, 0.12)
    face["left"].text(d, "LEFT", 0.0, 0.5, 0.1)
    face["back"].text(d, "BACK", -0.15, 0.15, 0.12)
    face["right"].text(d, "RIGHT", 0.0, 0.15, 0.08)
    face["bottom"].text(d, "BOTTOM", 0.0, 0.0, 0.08)
    face["inner"].text(d, "INNER", 0.0, 0.65, 0.07)
    face["armtop"].text(d, "TOP", -0.35, 0.0, 0.06)
    top = face["top"]
    top.text(d, "TOP", -0.02, 0.0, 0.08)
    red = (200, 30, 30)
    fill_polygon(d, [top.px(u, v) for u, v in ((0.27, 0.19), (0.33, 0.19), (0.33, -0.02), (0.27, -0.02))], red)
    fill_polygon(d, [top.px(u, v) for u, v in ((0.19, -0.02), (0.41, -0.02), (0.30, -0.22))], red)  # tip toward -Y

    # Normal map (OpenGL: R = +u, G = +v): flat, plus a raised ring on the arm's front face.
    n = np.zeros((ATLAS_H, ATLAS_W, 4), np.uint8)
    n[...] = (128, 128, 255, 255)
    front = face["front"]
    ring_u, ring_v, radius, width = -0.35, 0.65, 0.07, 0.02
    ys, xs = np.mgrid[0:CELL, 0:CELL] + 0.5  # pixel centres within the front cell
    u = front.centre[0] + (xs - CELL / 2) / front.scale
    v = front.centre[1] - (ys - CELL / 2) / front.scale
    du, dv = u - ring_u, v - ring_v
    r = np.maximum(np.hypot(du, dv), 1e-9)
    h = np.exp(-((r - radius) / width) ** 2)
    dh_dr = h * -2 * (r - radius) / width ** 2
    k = 1 / (np.sqrt(2) / width * np.exp(-0.5))  # steepest slope -> 45 degrees
    nx, ny = -k * dh_dr * du / r, -k * dh_dr * dv / r
    nz = np.ones_like(nx)
    length = np.sqrt(nx ** 2 + ny ** 2 + nz ** 2)
    cell = n[int(front.cell_y - CELL / 2):int(front.cell_y + CELL / 2), int(front.cell_x - CELL / 2):int(front.cell_x + CELL / 2)]
    cell[..., 0] = np.round((nx / length * 0.5 + 0.5) * 255)
    cell[..., 1] = np.round((ny / length * 0.5 + 0.5) * 255)
    cell[..., 2] = np.round((nz / length * 0.5 + 0.5) * 255)
    # The ring's outer slope on the -u side faces -u (R < 128), on the +v side faces up (G > 128).
    x, y = front.px(ring_u - radius - width / 2, ring_v)
    assert n[int(y), int(x), 0] < 118, n[int(y), int(x)]
    x, y = front.px(ring_u, ring_v + radius + width / 2)
    assert n[int(y), int(x), 1] > 138, n[int(y), int(x)]

    mat, bsdf = principled_material("ip_calib_l")
    tree = mat.node_tree
    tree.links.new(image_node(mat, make_image("ip_calib_l_d", d, False)).outputs["Color"], bsdf.inputs["Base Color"])
    normal_map = tree.nodes.new("ShaderNodeNormalMap")
    normal_map.uv_map = "UVMap"
    tree.links.new(image_node(mat, make_image("ip_calib_l_n", n, True)).outputs["Color"], normal_map.inputs["Color"])
    tree.links.new(normal_map.outputs["Normal"], bsdf.inputs["Normal"])
    mat["xiv_variants"] = {"red": {"diffuse": [1.0, 0.2, 0.2]}}

    face_list = [face[nm] for nm in names]
    return mesh_object("ip_calib", verts, faces, [f.uv for f in face_list], ["ip_calib_l"])


def build_box(name, centre, size, material):
    """A cube whose every face shows the whole texture (UV 0..1), upright as seen from outside."""
    c, s = np.array(centre, np.float64), size / 2
    verts = [c + s * np.array((x, y, z)) for z in (-1, 1) for y in (-1, 1) for x in (-1, 1)]
    faces, uvs = [], []
    for normal, (ua, va) in AXES.items():
        nrm, ua, va = np.array(normal, np.float64), np.array(ua, np.float64), np.array(va, np.float64)
        quad = [c + s * (nrm + a * ua + b * va) for a, b in ((-1, -1), (1, -1), (1, 1), (-1, 1))]  # CCW from outside
        faces.append([min(range(8), key=lambda i: np.linalg.norm(verts[i] - q)) for q in quad])
        uvs.append(lambda p, ua=ua, va=va: (0.5 + np.dot(p - c, ua) / size, 0.5 + np.dot(p - c, va) / size))
    return mesh_object(name, verts, faces, uvs, [material])


def build_scene(separate=False):
    bpy.ops.wm.read_factory_settings(use_empty=True)
    root = build_l()

    mat, bsdf = principled_material("ip_calib_glow")
    bsdf.inputs["Base Color"].default_value = (0.5, 0.5, 0.5, 1.0)
    bsdf.inputs["Emission Color"].default_value = (1.0, 0.5, 0.1, 1.0)
    bsdf.inputs["Emission Strength"].default_value = 2.0
    glow = build_box("ip_calib_glow", (1.2, 0.0, 0.15), 0.3, "ip_calib_glow")

    size = 256
    q = np.zeros((size, size, 4), np.uint8)
    half = size // 2
    q[:half, :half, 0] = 255   # top left: R only
    q[:half, half:, 1] = 255   # top right: G only
    q[half:, :half, 2] = 255   # bottom left: B only
    q[half:, half:, 3] = 255   # bottom right: A only
    make_image("ip_calib_spec_quadrants", q, True)
    labels = np.full((size, size, 4), 255, np.uint8)
    labels[..., :3] = 200
    labels[half - 2:half + 2, :, :3] = 90
    labels[:, half - 2:half + 2, :3] = 90
    for text, x, y in (("R", 64, 64), ("G", 192, 64), ("B", 64, 192), ("A", 192, 192)):
        draw_text(labels, text, x, y, 70)
    mat, bsdf = principled_material("ip_calib_spec")
    mat.node_tree.links.new(image_node(mat, make_image("ip_calib_spec_d", labels, False)).outputs["Color"],
                            bsdf.inputs["Base Color"])
    mat["xiv_specular_image"] = "ip_calib_spec_quadrants"
    spec = build_box("ip_calib_spec", (0.8, 0.0, 0.15), 0.3, "ip_calib_spec")

    if not separate:
        for child in (glow, spec):
            child.parent = root
    for obj in (root, glow, spec):
        check_uv_orientation(obj)
    return root


def main(argv):
    parser = argparse.ArgumentParser(prog="calib_prop.py")
    parser.add_argument("--out", required=True)
    parser.add_argument("--save-blend", help="also save the built scene here (images packed)")
    parser.add_argument("--separate", action="store_true",
                        help="three single-mesh models (ip_calib, ip_calib_glow, ip_calib_spec) instead of one")
    parser.add_argument("--prefix", default=export_bg.DEFAULT_PREFIX)
    parser.add_argument("--xivpy", default=export_bg.DEFAULT_XIVPY)
    parser.add_argument("--texconv", default=export_bg.DEFAULT_TEXCONV)
    parser.add_argument("--normal-blue", type=int, default=export_bg.DEFAULT_NORMAL_BLUE)
    args = parser.parse_args(argv)
    build_scene(args.separate)
    if args.save_blend:
        path = os.path.abspath(args.save_blend)
        os.makedirs(os.path.dirname(path), exist_ok=True)
        bpy.ops.wm.save_as_mainfile(filepath=path, compress=True)
    export_bg.export(args.out, args.prefix, None, args.xivpy, args.texconv, args.normal_blue)


if __name__ == "__main__":
    try:
        main(sys.argv[sys.argv.index("--") + 1:] if "--" in sys.argv else [])
    except export_bg.ExportError as error:
        print("calib_prop: " + str(error))
        sys.exit(1)
