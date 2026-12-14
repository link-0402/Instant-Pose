"""Export clean Blender meshes (rigid props, no bones) as FFXIV bgparts game files that load as BgObjects:
bgparts/<model>.mdl, material/<material>.mtrl (bg.shpk) and texture/<material>_{d,n,s}.tex (BC1/BC7 with a full mip
chain), plus manifest.json (game path -> file, bounds per model).

Run it in a headless Blender, never the user's open one:
  blender-run.ps1 -Script export_bg.py -- --blend scene.blend --out <dir>
      [--prefix bg/ffxiv/zzz_instantpose/studio] [--collection NAME] [--xivpy <folder>] [--texconv <texconv.exe>]
      [--normal-blue 128]
or import it and call export() (calib_prop.py does).

Every object without a parent in scope (the scene, or --collection) is one model; its mesh children are merged into it.
Positions are Blender world space minus the root's world position, so rotation and scale are applied and the root's
origin is the model's origin. Conventions (axes, UVs, tangents, texture channels) and what is still unverified are in
README.md.
"""
import argparse
import json
import os
import re
import shutil
import struct
import subprocess
import sys
import tempfile

import numpy as np
import bpy

DEFAULT_PREFIX = "bg/ffxiv/zzz_instantpose/studio"
DEFAULT_XIVPY = r"E:\FFXIVmods\VSC Projects\Instant Edit\Blender-Addon"
DEFAULT_TEXCONV = r"E:\FFXIVmods\FFXIV TexTools\FFXIV_TexTools\converters\texconv.exe"
DEFAULT_NORMAL_BLUE = 128
MAX_VERTICES = 65535  # u16 indices, per mesh

# Vertex layout of vanilla bgparts models (the barrel and 252 of 276 furniture models): stream 0 position HALF4
# (stride 8), stream 1 normal HALF4, tangent-slot NBYTE4, UV HALF2 (stride 16).
STREAM1 = np.dtype([("normal", "<f2", 4), ("tangent", "u1", 4), ("uv", "<f2", 2)])

# The bg.shpk material, laid out like the vanilla barrel's (bg/ffxiv/fst_f1/twn/common/material/f1t0_a0_g000a_h.mtrl):
# no keys, shader flags 0x0D, three samplers, 18 constants with the barrel's values.
MTRL_VERSION = 0x01030000
MTRL_ADDITIONAL = bytes.fromhex("130002000000803f0000803f0000803f0000803f0000000000000000000000000000803f")
SHADER_FLAGS = 0x0D
SAMPLER_FLAGS = 0x000F8340
SAMPLERS = (0x1E6FEF9C, 0xAAB4D9E9, 0x1BBC2F12)  # g_SamplerColorMap0, g_SamplerNormalMap0, g_SamplerSpecularMap0
G_DIFFUSE_COLOR = 0x2C2A34DD
G_EMISSIVE_COLOR = 0x38A64362
G_NORMAL_SCALE = 0xB5545FBB
BG_CONSTANTS = (
    (0x59BDA0B1, (0.0,)),                  # g_ShaderID
    (G_DIFFUSE_COLOR, (1.0, 1.0, 1.0)),
    (0x141722D5, (1.0, 1.0, 1.0)),         # g_SpecularColor
    (G_EMISSIVE_COLOR, (0.0, 0.0, 0.0)),
    (G_NORMAL_SCALE, (1.0,)),
    (0x8F8B0070, (0.0,)),                  # g_HeightScale
    (0xB7FA33E2, (1.0,)),                  # g_SSAOMask
    (0xBFE9D12D, (1.0,)),
    (0xA5D02C52, (1.0, 1.0, 1.0, 1.0)),    # g_ColorUVScale
    (0x8D03A782, (1.0, 1.0, 1.0, 1.0)),    # g_SpecularUVScale
    (0xBB99CF76, (1.0, 1.0, 1.0, 1.0)),    # g_NormalUVScale
    (0x8981D4D9, (0.0,)),                  # g_DetailID
    (0xDD93D839, (128 / 255,) * 3),        # g_DetailColor
    (0xF769298E, (0.3, 0.3, 0.3, 0.3)),
    (0x9F42EDA2, (1.0,)),                  # g_DetailNormalScale
    (0x025A9BEE, (4.0, 4.0, 4.0, 4.0)),    # g_DetailNormalUvScale
    (0xC63D9716, (4.0, 4.0, 4.0, 4.0)),    # g_DetailColorUvScale
    (0x07EDA444, (0.0, 0.0, 0.0, 1.0)),    # g_AlphaMultiParam
)

# .tex format codes and the texconv formats that make them; DXGI ids as DDS files carry them.
TEX_FORMATS = {"BC1": (0x3420, "BC1_UNORM", 8), "BC7": (0x6432, "BC7_UNORM", 16)}
DXGI_TO_TEX = {71: (0x3420, 8), 72: (0x3420, 8), 77: (0x3431, 16), 83: (0x6230, 16), 98: (0x6432, 16), 99: (0x6432, 16)}
FOURCC_TO_DXGI = {b"DXT1": 71, b"DXT5": 77, b"ATI2": 83, b"BC5U": 83}


class ExportError(Exception):
    pass


# ---- helpers -------------------------------------------------------------------------------------------------------

def load_xivpy(path):
    """Import Instant Edit's xivpy from ``path`` (the xivpy folder or its parent). Magic Fit's vendored copy crashes on
    bg models, so any other xivpy already imported is dropped first."""
    path = os.path.abspath(path)
    if os.path.basename(path).lower() == "xivpy":
        path = os.path.dirname(path)
    if not os.path.isfile(os.path.join(path, "xivpy", "model", "file.py")):
        raise ExportError("no xivpy under %s (pass --xivpy <Instant Edit>/Blender-Addon)" % path)
    for name in [n for n in sys.modules if n == "xivpy" or n.startswith("xivpy.")]:
        del sys.modules[name]
    if path in sys.path:
        sys.path.remove(path)
    sys.path.insert(0, path)
    import xivpy.model as xm
    return xm


def game_name(name):
    out = re.sub(r"[^a-z0-9_]+", "_", name.lower()).strip("_")
    if not out:
        raise ExportError("%r has no letters or digits to make a file name from" % name)
    return out


def to_game(v):
    """Blender (x, y, z) -> game (x, z, -y), Instant Edit's blend_to_xiv_space: Blender's up (+Z) is game up (+Y) and
    Blender's front (-Y, where the viewer stands) is game +Z. A rotation, so winding and handedness are kept."""
    return np.stack((v[:, 0], v[:, 2], -v[:, 1]), axis=1)


def normalise(v):
    length = np.linalg.norm(v, axis=1, keepdims=True)
    return v / np.where(length == 0, 1, length)


def lin_to_srgb(lin):
    lin = np.clip(lin, 0, None)
    return np.where(lin <= 0.0031308, lin * 12.92, 1.055 * np.power(lin, 1 / 2.4) - 0.055)


# ---- geometry ------------------------------------------------------------------------------------------------------

def object_corners(obj, origin, notes):
    """The triangulated corners of mesh object ``obj`` in game space relative to ``origin`` (a world position), grouped by
    material: {material: dict(pos, nrm, bit, sign, uv)}, three corners per triangle in winding order."""
    mod = obj.modifiers.new("__bg_export_triangulate", "TRIANGULATE")
    mod.min_vertices = 4
    mod.keep_custom_normals = True  # without it the custom split normals are lost (measured in Blender 5.2)
    try:
        depsgraph = bpy.context.evaluated_depsgraph_get()
        me = bpy.data.meshes.new_from_object(obj.evaluated_get(depsgraph), preserve_all_data_layers=True,
                                             depsgraph=depsgraph)
    finally:
        obj.modifiers.remove(mod)
    try:
        loops = len(me.loops)
        if loops == 0:
            notes.append("%s: no faces, skipped" % obj.name)
            return {}
        layers = obj.data.uv_layers
        uv_name = next((layer.name for layer in layers if layer.active_render), None)
        if uv_name is None and layers.active is not None:
            uv_name = layers.active.name
        if uv_name is None or uv_name not in me.uv_layers:
            raise ExportError("%s has no UV map (one is needed for textures and tangents)" % obj.name)
        if len(layers) > 1:
            notes.append("%s: %d UV maps, exported '%s' (the render one)" % (obj.name, len(layers), uv_name))

        corner_vert = np.empty(loops, np.int32)
        me.loops.foreach_get("vertex_index", corner_vert)
        co = np.empty(len(me.vertices) * 3, np.float32)
        me.vertices.foreach_get("co", co)
        nrm = np.empty(loops * 3, np.float32)
        me.corner_normals.foreach_get("vector", nrm)
        uv = np.empty(loops * 2, np.float32)
        me.uv_layers[uv_name].uv.foreach_get("vector", uv)
        me.calc_tangents(uvmap=uv_name)
        bit = np.empty(loops * 3, np.float32)
        me.loops.foreach_get("bitangent", bit)
        sign = np.empty(loops, np.float32)
        me.loops.foreach_get("bitangent_sign", sign)
        polys = len(me.polygons)
        start = np.empty(polys, np.int32)
        total = np.empty(polys, np.int32)
        mat_index = np.empty(polys, np.int32)
        me.polygons.foreach_get("loop_start", start)
        me.polygons.foreach_get("loop_total", total)
        me.polygons.foreach_get("material_index", mat_index)
    finally:
        bpy.data.meshes.remove(me)
    if (total != 3).any():
        raise ExportError("%s: triangulation left %d non-triangles" % (obj.name, int((total != 3).sum())))

    nrm = nrm.reshape(-1, 3).astype(np.float64)
    bit = bit.reshape(-1, 3).astype(np.float64)
    zero = np.linalg.norm(bit, axis=1) < 1e-6
    if zero.any():
        # Degenerate UVs: any direction across the normal; the normal map can't be right there anyway.
        other = np.where(np.abs(nrm[zero, 0:1]) < 0.9, [[1.0, 0.0, 0.0]], [[0.0, 1.0, 0.0]])
        bit[zero] = np.cross(nrm[zero], other)
        sign[zero] = 1.0
        notes.append("%s: %d corners have degenerate UVs (no tangent), filled in" % (obj.name, int(zero.sum())))

    world = np.array(obj.matrix_world, dtype=np.float64)
    m3 = world[:3, :3]
    det = np.linalg.det(m3)
    if abs(det) < 1e-12:
        raise ExportError("%s has zero scale" % obj.name)
    pos = co.reshape(-1, 3).astype(np.float64)[corner_vert] @ m3.T + (world[:3, 3] - origin)
    nrm = normalise(nrm @ np.linalg.inv(m3))     # inverse transpose
    bit = normalise(bit @ m3.T)                   # dP/dv, a derivative of position: moves with the matrix
    tri = start[:, None] + np.arange(3)[None, :]
    if det < 0:                                   # mirrored: keep CCW from outside and the tangent frame's handedness
        tri = tri[:, ::-1]
        sign = -sign
    uv = uv.reshape(-1, 2).astype(np.float64)

    slots = obj.material_slots
    out = {}
    for index in np.unique(mat_index):
        mat = slots[index].material if index < len(slots) else None
        if mat is None:
            raise ExportError("%s: faces use an empty material slot (%d)" % (obj.name, index))
        corners = tri[mat_index == index].ravel()
        out[mat] = dict(pos=to_game(pos[corners]), nrm=to_game(nrm[corners]), bit=to_game(bit[corners]),
                        sign=sign[corners], uv=uv[corners])
    return out


def pack_vertices(name, pos, nrm, bit, sign, uv):
    """Encode corners as vanilla bg vertices and merge equal ones: (stream 0, stream 1, u16 indices).
    The tangent slot holds the bitangent (Blender's, which is dP/dv with V up), bytes (b + 1) * 127.5, w 255 for a
    right-handed frame and 0 for a mirrored one: the vanilla barrel's convention and Instant Edit's exporter's. V is
    flipped (game V runs down the image)."""
    n = len(pos)
    s0 = np.zeros((n, 4), "<f2")
    s0[:, :3] = pos
    s0[:, 3] = 1.0
    s1 = np.zeros(n, STREAM1)
    s1["normal"][:, :3] = nrm
    s1["tangent"][:, :3] = np.round((np.clip(bit, -1, 1) + 1) * 127.5).astype(np.uint8)
    s1["tangent"][:, 3] = np.where(sign < 0, 0, 255)
    s1["uv"][:, 0] = uv[:, 0]
    s1["uv"][:, 1] = 1.0 - uv[:, 1]
    # Corners are one vertex when position, UV and handedness are equal and normal and bitangent agree to 1/64 (about
    # 1 degree): exact bytes would split corners whose bitangent sits on a byte's rounding edge (0.000004 vs -0.000006
    # measured on a quad). The first corner's values are kept.
    rows = np.ascontiguousarray(np.concatenate([
        s0.view(np.uint8).reshape(n, 8), s1["uv"].view(np.uint8).reshape(n, 4), s1["tangent"][:, 3:4],
        np.round(nrm * 64).astype(np.int8).view(np.uint8), np.round(np.clip(bit, -1, 1) * 64).astype(np.int8).view(np.uint8)], 1))
    keys = rows.view(np.dtype((np.void, rows.shape[1]))).ravel()
    _unique, first, inverse = np.unique(keys, return_index=True, return_inverse=True)
    order = np.argsort(first, kind="stable")
    number = np.empty(len(order), np.int64)
    number[order] = np.arange(len(order))
    if len(order) > MAX_VERTICES:
        raise ExportError("%s: %d vertices after splitting by normals and UVs; a mesh holds at most %d. Split the "
                          "object or give part of it another material." % (name, len(order), MAX_VERTICES))
    keep = first[order]
    return s0[keep], s1[keep], number[inverse.ravel()].astype("<u2")


def build_model(xm, meshes, materials):
    """A one-LOD bg model: ``meshes`` is a list of (stream 0, stream 1, indices, material index), laid out like vanilla
    multi-mesh bgparts (per mesh stream 0 then stream 1, back to back; indices mesh-local, start_idx cumulative)."""
    model = xm.XIVModel()
    vbuf, ibuf, start = bytearray(), bytearray(), 0
    for s0, s1, idx, mat in meshes:
        decl = xm.VertexDeclaration()
        decl.create_element(xm.VertexType.HALF4, xm.VertexUsage.POSITION, 0)
        decl.create_element(xm.VertexType.HALF4, xm.VertexUsage.NORMAL, 1)
        decl.create_element(xm.VertexType.NBYTE4, xm.VertexUsage.TANGENT, 1)
        decl.create_element(xm.VertexType.HALF2, xm.VertexUsage.UV, 1)
        model.vertex_declarations.append(decl)
        off0 = len(vbuf)
        vbuf += s0.tobytes()
        off1 = len(vbuf)
        vbuf += s1.tobytes()
        model.meshes.append(xm.Mesh(vertex_count=len(s0), idx_count=len(idx), material_idx=mat, submesh_index=0,
                                    submesh_count=0, bone_table_idx=255, start_idx=start,
                                    vertex_buffer_offset=[off0, off1, 0], vertex_buffer_stride=[8, 16, 0],
                                    vertex_stream_count=2))
        ibuf += idx.tobytes()
        start += len(idx)
    ibuf += b"\0" * (-len(ibuf) % 16)
    count = len(meshes)
    model.materials = list(materials)
    model.mesh_header.flags1 = xm.ModelFlags1.WAVING_ANIMATION_DISABLED
    model.mesh_header.model_clip_distance = 6400.0  # the barrel's; with LOD ranges 0 this rendered in game (ip_cube)
    model.set_lod_count(1)
    model.header.enable_idx_buffer_stream = True
    model.lods = [xm.Lod(mesh_idx=0, mesh_count=count, model_lod_range=0.0, texture_lod_range=0.0,
                         water_mesh_idx=count, shadow_mesh_idx=count, vertical_fog_mesh_idx=count,
                         vertex_buffer_size=len(vbuf), idx_buffer_size=len(ibuf), vertex_data_offset=0,
                         idx_data_offset=len(vbuf), edge_geometry_data_offset=len(vbuf))]
    model.lods += [xm.Lod(mesh_idx=count, water_mesh_idx=count, shadow_mesh_idx=count, vertical_fog_mesh_idx=count)
                   for _ in range(2)]
    model.header.vert_offset = [0, 0, 0]
    model.header.idx_offset = [len(vbuf), 0, 0]
    model.header.vert_buffer_size = [len(vbuf), 0, 0]
    model.header.idx_buffer_size = [len(ibuf), 0, 0]
    drawn = np.concatenate([s0[:, :3].astype(np.float32) for s0, _s1, _i, _m in meshes])
    box = xm.BoundingBox.from_array(drawn)
    model.bounding_box = box
    model.mdl_bounding_box = box.copy()
    model.mesh_header.radius = float(box.radius())  # vanilla: length of the largest |coordinate| per axis
    model.buffers = bytes(vbuf + ibuf)
    return model.to_bytes(), box


def verify_model(xm, data, meshes):
    """Re-read a written model and check that its buffers are exactly what was packed; returns the share of triangles
    whose CCW winding agrees with their vertex normals."""
    model = xm.XIVModel.from_bytes(data)
    lod, buf = model.lods[0], model.buffers
    if model.header.lod_count != 1 or len(model.meshes) != len(meshes) or model.bones:
        raise ExportError("re-read model has the wrong layout")
    agree = total = 0
    for mesh, (s0, s1, idx, mat) in zip(model.meshes, meshes):
        n = mesh.vertex_count
        got0 = np.frombuffer(buf, "<f2", n * 4, lod.vertex_data_offset + mesh.vertex_buffer_offset[0]).reshape(n, 4)
        got1 = np.frombuffer(buf, STREAM1, n, lod.vertex_data_offset + mesh.vertex_buffer_offset[1])
        got_idx = np.frombuffer(buf, "<u2", mesh.idx_count, lod.idx_data_offset + mesh.start_idx * 2)
        if (got0.tobytes() != s0.tobytes() or got1.tobytes() != s1.tobytes() or got_idx.tobytes() != idx.tobytes()
                or mesh.material_idx != mat):
            raise ExportError("re-read model differs from what was written")
        p = got0[:, :3].astype(np.float64)
        t = got_idx.reshape(-1, 3).astype(np.int64)
        face = np.cross(p[t[:, 1]] - p[t[:, 0]], p[t[:, 2]] - p[t[:, 0]])
        vn = got1["normal"][:, :3].astype(np.float64)[t].sum(1)
        agree += int(((face * vn).sum(1) > 0).sum())
        total += len(t)
    return agree / max(total, 1)


# ---- materials and textures ----------------------------------------------------------------------------------------

def write_mtrl(textures, diffuse=(1.0, 1.0, 1.0), emissive=(0.0, 0.0, 0.0), normal_scale=1.0):
    """A bg.shpk material with the barrel's layout: ``textures`` are the _d, _n and _s game paths."""
    values = {cid: tuple(v) for cid, v in BG_CONSTANTS}
    values[G_DIFFUSE_COLOR] = tuple(float(x) for x in diffuse)
    values[G_EMISSIVE_COLOR] = tuple(float(x) for x in emissive)
    values[G_NORMAL_SCALE] = (float(normal_scale),)
    pool, offsets = bytearray(), {}

    def add(text):
        if text not in offsets:
            offsets[text] = len(pool)
            pool.extend(text.encode() + b"\0")
        return offsets[text]

    tex = [add(t) for t in textures]
    sets = [add("map1"), add("colorSet1")]
    shader = add("bg.shpk")
    pool += b"\0" * (-len(pool) % 4)
    consts, block = bytearray(), bytearray()
    for cid, _default in BG_CONSTANTS:
        consts += struct.pack("<IHH", cid, len(block), 4 * len(values[cid]))
        block += struct.pack("<%df" % len(values[cid]), *values[cid])
    samplers = b"".join(struct.pack("<IIB3x", sid, SAMPLER_FLAGS, i) for i, sid in enumerate(SAMPLERS))
    body = bytearray()
    for off in tex + sets:
        body += struct.pack("<HH", off, 0)
    body += pool + MTRL_ADDITIONAL
    body += struct.pack("<HHHHHH", len(block), 0, len(BG_CONSTANTS), len(SAMPLERS), SHADER_FLAGS, 0)
    body += consts + samplers + block
    head = struct.pack("<IHHHHBBBB", MTRL_VERSION, 16 + len(body), 0, len(pool), shader, len(tex), 1, 1,
                       len(MTRL_ADDITIONAL))
    return head + bytes(body)


def principled(mat):
    if not mat.node_tree:
        return None
    nodes = mat.node_tree.nodes
    output = next((n for n in nodes if n.type == "OUTPUT_MATERIAL" and n.is_active_output), None)
    if output is not None and output.inputs["Surface"].is_linked:
        node = output.inputs["Surface"].links[0].from_node
        if node.type == "BSDF_PRINCIPLED":
            return node
    return next((n for n in nodes if n.type == "BSDF_PRINCIPLED"), None)


def linked_image(socket, what, notes):
    """(image, output socket name) of an Image Texture node linked straight into ``socket``, else (None, None)."""
    if socket is None or not socket.is_linked:
        return None, None
    link = socket.links[0]
    if link.from_node.type == "TEX_IMAGE" and link.from_node.image is not None:
        return link.from_node.image, link.from_socket.name
    notes.append("%s: only an Image Texture node linked straight in is exported; '%s' ignored" % (what, link.from_node.name))
    return None, None


def image_rgba(image, srgb):
    """An image's pixels as top-down RGBA bytes (Blender stores rows bottom-up; .tex rows run top-down, which with
    game V = 1 - Blender V keeps the texture on the faces as Blender shows it). Byte images give their stored values;
    float images are linear, so colour data is encoded to sRGB."""
    width, height = image.size
    if width == 0 or height == 0:
        raise ExportError("image '%s' has no pixels (missing file?)" % image.name)
    channels = image.channels
    px = np.empty(width * height * channels, np.float32)
    image.pixels.foreach_get(px)
    px = px.reshape(height, width, channels)[::-1]
    rgba = np.ones((height, width, 4), np.float32)
    if channels >= 3:
        rgba[..., :min(channels, 4)] = px[..., :4]
    else:
        rgba[..., :3] = px[..., :1]
        if channels == 2:
            rgba[..., 3] = px[..., 1]
    if image.is_float and srgb:
        rgba[..., :3] = lin_to_srgb(rgba[..., :3])
    return np.round(np.clip(rgba, 0, 1) * 255).astype(np.uint8)


def solid(rgba, size=4):
    return np.tile(np.asarray(rgba, np.uint8), (size, size, 1))


def resample(channel, height, width):
    h, w = channel.shape
    return channel[(np.arange(height) * h // height)[:, None], (np.arange(width) * w // width)[None, :]]


def material_textures(mat, normal_blue, notes):
    """The _d, _n and _s pixels of a material (top-down RGBA bytes) and its normal scale."""
    what = "material '%s'" % mat.name
    bsdf = principled(mat)
    inputs = bsdf.inputs if bsdf is not None else {}
    if bsdf is None:
        notes.append("%s: no Principled BSDF; white with flat normals" % what)

    base = inputs.get("Base Color")
    image, _out = linked_image(base, what, notes)
    if image is not None:
        d = image_rgba(image, srgb=True)
        alpha_image, alpha_out = linked_image(inputs.get("Alpha"), what, notes)
        if alpha_image != image or alpha_out != "Alpha":
            d[..., 3] = 255
    else:
        colour = base.default_value[:3] if base is not None else (1.0, 1.0, 1.0)
        d = solid([*np.round(lin_to_srgb(np.asarray(colour)) * 255).astype(int), 255])
        notes.append("%s: _d is a 4x4 placeholder of the Base Color value (no image)" % what)

    normal_image, normal_scale = None, 1.0
    socket = inputs.get("Normal")
    if socket is not None and socket.is_linked:
        node = socket.links[0].from_node
        if node.type == "NORMAL_MAP":
            if node.space != "TANGENT":
                notes.append("%s: Normal Map node in %s space; read as tangent space" % (what, node.space))
            normal_scale = float(node.inputs["Strength"].default_value)
            normal_image, _out = linked_image(node.inputs["Color"], what, notes)
            if normal_image is not None and normal_image.colorspace_settings.name != "Non-Color":
                notes.append("%s: normal map image '%s' is not Non-Color; its stored values are used as they are"
                             % (what, normal_image.name))
        else:
            notes.append("%s: Normal input is not a Normal Map node; flat normals" % what)
    if normal_image is not None:
        n = image_rgba(normal_image, srgb=False)
        n[..., 2] = normal_blue  # vanilla bg _n blue is not the normal's Z (see README)
        n[..., 3] = 255          # opacity for alpha-tested materials (vanilla: 255)
    else:
        n = solid([128, 128, normal_blue, 255])
        notes.append("%s: _n is a flat 4x4 placeholder (no normal map)" % what)

    override = mat.get("xiv_specular_image")
    if override:
        image = bpy.data.images.get(str(override))
        if image is None:
            raise ExportError("%s: xiv_specular_image '%s' is not an image in this file" % (what, override))
        s = image_rgba(image, srgb=False)
    else:
        # R specular level, G 1 - roughness (both guesses, see README), B 0 (blue in _s renders the surface black in
        # game, measured on the calibration prop), A 255. Metallic is not exported.
        layers, size = [], None
        for name, default in (("Specular IOR Level", 0.5), ("Roughness", 0.5)):
            socket = inputs.get(name)
            image, _out = linked_image(socket, what, notes)
            if image is not None:
                layer = image_rgba(image, srgb=False)[..., 0].astype(np.float64) / 255
                size = max(size or layer.shape, layer.shape)
            else:
                layer = float(socket.default_value) if socket is not None else default
            layers.append(layer)
        if size is None:
            notes.append("%s: _s is a 4x4 placeholder of the socket values (no images)" % what)
        height, width = size or (4, 4)
        planes = [resample(l, height, width) if isinstance(l, np.ndarray) else np.full((height, width), l) for l in layers]
        s = np.empty((height, width, 4), np.uint8)
        s[..., 0] = np.round(np.clip(planes[0], 0, 1) * 255)
        s[..., 1] = np.round(np.clip(1 - planes[1], 0, 1) * 255)
        s[..., 2] = 0
        s[..., 3] = 255
    return d, n, s, normal_scale


def colour_property(mat, key):
    value = mat.get(key)
    if value is None:
        return None
    value = [float(x) for x in value]
    if len(value) not in (3, 4):
        raise ExportError("material '%s': %s needs 3 numbers" % (mat.name, key))
    return value[:3]


def material_colours(mat, notes):
    """(g_DiffuseColor, g_EmissiveColor): custom properties xiv_diffuse_color / xiv_emissive_color, else white and the
    Principled emission (colour x strength, linear)."""
    diffuse = colour_property(mat, "xiv_diffuse_color") or [1.0, 1.0, 1.0]
    emissive = colour_property(mat, "xiv_emissive_color")
    if emissive is None:
        bsdf = principled(mat)
        emissive = [0.0, 0.0, 0.0]
        if bsdf is not None:
            colour, strength = bsdf.inputs["Emission Color"], bsdf.inputs["Emission Strength"]
            if colour.is_linked or strength.is_linked:
                notes.append("material '%s': bg.shpk has no emissive texture; emission uses the socket values" % mat.name)
            emissive = [round(float(c) * float(strength.default_value), 6) for c in colour.default_value[:3]]
    return diffuse, emissive


def material_variants(mat):
    """{variant: dict(diffuse, emissive)} from the custom property xiv_variants (a dict or JSON text), e.g.
    {"white": {"diffuse": [1, 1, 1]}, "black": {"diffuse": [0.05, 0.05, 0.05]}}. Missing colours keep the base's."""
    raw = mat.get("xiv_variants")
    if raw is None:
        return {}
    data = json.loads(raw) if isinstance(raw, str) else (raw.to_dict() if hasattr(raw, "to_dict") else dict(raw))
    return parse_variants("material '%s'" % mat.name, data)


VARIANT_KEYS = {"diffuse", "emissive", "target_srgb", "emissive_colour"}


def parse_variants(what, data):
    out = {}
    for name, spec in data.items():
        spec = dict(spec)
        unknown = set(spec) - VARIANT_KEYS
        if unknown:
            raise ExportError("%s variant '%s': unknown keys %s" % (what, name, sorted(unknown)))
        out[game_name(name)] = {k: [float(x) for x in v][:3] for k, v in spec.items()}
    return out


def load_variants(path):
    """{material name: dict(default, variants, brighten, strength)} from a variants file (format: variants.json's _about).
    A material listed there takes its variants from the file instead of its xiv_variants property."""
    with open(path, encoding="utf-8") as f:
        data = json.load(f)
    strength = float(data.get("emissive_strength", 1.0))
    palettes = data.get("palettes", {})
    out = {}
    for mat_name, entry in data.get("materials", {}).items():
        what = "%s: material '%s'" % (os.path.basename(path), mat_name)
        variants = entry.get("variants")
        if variants is None:
            if entry.get("palette") not in palettes:
                raise ExportError("%s needs variants or a palette from palettes" % what)
            variants = palettes[entry["palette"]]
        variants = parse_variants(what, variants)
        default = entry.get("default")
        if default is not None and game_name(default) not in variants:
            raise ExportError("%s: default '%s' is not one of its variants" % (what, default))
        out[mat_name] = dict(default=game_name(default) if default else None, variants=variants,
                             brighten=bool(entry.get("brighten_texture", False)), strength=strength)
    return out


def srgb_to_lin(srgb):
    return np.where(srgb <= 0.04045, srgb / 12.92, np.power((srgb + 0.055) / 1.055, 2.4))


def variant_colours(spec, diffuse, emissive, mean_lin, strength):
    """(g_DiffuseColor, g_EmissiveColor) of a variant. target_srgb: the tint that brings the baked colour map's mean
    (linear, per channel) to that sRGB colour; emissive_colour: times the file's emissive_strength. diffuse and
    emissive are raw values. Anything unset keeps the material's own."""
    if "target_srgb" in spec:
        target = srgb_to_lin(np.asarray(spec["target_srgb"], np.float64))
        diffuse = [round(float(x), 5) for x in target / np.maximum(mean_lin, 1e-4)]
    if "diffuse" in spec:
        diffuse = spec["diffuse"]
    if "emissive_colour" in spec:
        emissive = [round(c * strength, 5) for c in spec["emissive_colour"]]
    if "emissive" in spec:
        emissive = spec["emissive"]
    return list(diffuse), list(emissive)


def write_dds_rgba(path, rgba):
    height, width = rgba.shape[:2]
    head = bytearray(128)
    struct.pack_into("<4sIIIIIII", head, 0, b"DDS ", 124, 0x100F, height, width, width * 4, 0, 1)
    struct.pack_into("<IIIIIIII", head, 76, 32, 0x41, 0, 32, 0x000000FF, 0x0000FF00, 0x00FF0000, 0xFF000000)
    struct.pack_into("<I", head, 108, 0x1000)
    with open(path, "wb") as f:
        f.write(bytes(head) + np.ascontiguousarray(rgba, np.uint8).tobytes())


def dds_to_tex(dds):
    """A block-compressed 2D DDS as a .tex: the 80-byte header (2D attribute 0x00800000, LOD table 0/1/2 like vanilla)
    in front of the same mip chain."""
    if dds[:4] != b"DDS ":
        raise ExportError("texconv wrote something that is not a DDS")
    height, width = struct.unpack_from("<II", dds, 12)
    mips = max(1, struct.unpack_from("<I", dds, 28)[0])
    fourcc = dds[84:88]
    if fourcc == b"DX10":
        dxgi, data = struct.unpack_from("<I", dds, 128)[0], dds[148:]
    else:
        dxgi, data = FOURCC_TO_DXGI.get(fourcc), dds[128:]
    if dxgi not in DXGI_TO_TEX:
        raise ExportError("unexpected DDS format %r / %r" % (fourcc, dxgi))
    fmt, block = DXGI_TO_TEX[dxgi]
    sizes = [((max(1, width >> i) + 3) // 4) * ((max(1, height >> i) + 3) // 4) * block for i in range(mips)]
    if mips > 13 or sum(sizes) != len(data):
        raise ExportError("DDS mip chain does not match its header (%d mips, %d bytes)" % (mips, len(data)))
    offsets = [80 + sum(sizes[:i]) for i in range(mips)] + [0] * (13 - mips)
    head = struct.pack("<IIHHHBB3I13I", 0x00800000, fmt, width, height, 1, mips, 0, 0, min(1, mips - 1),
                       min(2, mips - 1), *offsets)
    return head + data


def compress(rgba, fmt, texconv, workdir, name, max_size=None):
    """RGBA bytes -> .tex in ``fmt`` (BC1/BC7) with a full mip chain, through texconv (no colour conversion: the pixels
    go in and come out as UNORM; mips are filtered with separate alpha). A side over ``max_size`` is scaled down,
    aspect kept, to a multiple of 4."""
    src = os.path.join(workdir, name + ".dds")
    out = os.path.join(workdir, "out")
    os.makedirs(out, exist_ok=True)
    write_dds_rgba(src, rgba)
    cmd = [texconv, "-nologo", "-y", "-f", TEX_FORMATS[fmt][1], "-m", "0", "-sepalpha", "-o", out, src]
    height, width = rgba.shape[:2]
    if max_size and max(width, height) > max_size:
        scale = max_size / max(width, height)
        cmd[1:1] = ["-w", str(max(4, int(round(width * scale / 4)) * 4)), "-h", str(max(4, int(round(height * scale / 4)) * 4))]
    elif height % 4 or width % 4:
        cmd.insert(1, "-pow2")
    run = subprocess.run(cmd, capture_output=True, text=True)
    path = os.path.join(out, name + ".dds")
    if run.returncode != 0 or not os.path.isfile(path):
        raise ExportError("texconv failed on %s: %s %s" % (name, run.stdout.strip(), run.stderr.strip()))
    with open(path, "rb") as f:
        return dds_to_tex(f.read())


def tex_info(tex):
    _attr, fmt, width, height, _depth, mips = struct.unpack_from("<IIHHHB", tex, 0)
    names = {v[0]: k for k, v in TEX_FORMATS.items()}
    return dict(format=names.get(fmt, hex(fmt)), width=width, height=height, mips=mips & 0x7F, bytes=len(tex))


# ---- export --------------------------------------------------------------------------------------------------------

def find_roots(collection):
    if collection:
        if collection not in bpy.data.collections:
            raise ExportError("no collection '%s'" % collection)
        scope = set(bpy.data.collections[collection].all_objects)
    else:
        scope = set(bpy.context.scene.objects)
    roots = [o for o in scope if o.parent is None or o.parent not in scope]
    out = []
    for root in sorted(roots, key=lambda o: o.name):
        parts = [o for o in [root, *root.children_recursive] if o in scope and o.type == "MESH" and not o.hide_render]
        if parts:
            out.append((root, parts))
    return out


def export(out_dir, prefix=DEFAULT_PREFIX, collection=None, xivpy=DEFAULT_XIVPY, texconv=DEFAULT_TEXCONV,
           normal_blue=DEFAULT_NORMAL_BLUE, log=print, variants=None, normal_format="bc7", max_texture=None):
    """Export the scene (or ``collection``) into ``out_dir``; returns the manifest. ``variants``: a variants file."""
    xm = load_xivpy(xivpy)
    if not os.path.isfile(texconv):
        raise ExportError("no texconv at %s (pass --texconv)" % texconv)
    if normal_format.upper() not in TEX_FORMATS:
        raise ExportError("--normal-format must be bc1 or bc7")
    opts = dict(texconv=texconv, normal_blue=normal_blue, normal_format=normal_format.upper(), max_texture=max_texture,
                variants=load_variants(variants) if variants else {})
    prefix = prefix.strip("/").lower()
    out_dir = os.path.abspath(out_dir)
    notes, files, models, materials, textures = [], {}, {}, {}, {}

    def put(kind, name, data):
        rel = "%s/%s" % (kind, name)
        game = "%s/%s" % (prefix, rel)
        if game in files:
            raise ExportError("two outputs want %s; rename one of the objects or materials" % game)
        path = os.path.join(out_dir, kind, name)
        os.makedirs(os.path.dirname(path), exist_ok=True)
        with open(path, "wb") as f:
            f.write(data)
        files[game] = rel
        return game

    roots = find_roots(collection)
    if not roots:
        raise ExportError("no mesh objects to export")
    workdir = tempfile.mkdtemp(prefix="export_bg_")
    try:
        done = {}  # material name -> (game name, base path, {variant: path}, default variant)
        for root, parts in roots:
            model_name = game_name(root.name)
            origin = np.array(root.matrix_world.translation, dtype=np.float64)
            grouped = {}
            for obj in parts:
                for mat, corners in object_corners(obj, origin, notes).items():
                    grouped.setdefault(mat.name, []).append(corners)
            if not grouped:
                notes.append("%s: nothing to export" % root.name)
                continue
            meshes, mat_paths = [], []
            for index, (mat_name, chunks) in enumerate(grouped.items()):
                joined = {k: np.concatenate([c[k] for c in chunks]) for k in chunks[0]}
                s0, s1, idx = pack_vertices("%s / %s" % (root.name, mat_name), **joined)
                meshes.append((s0, s1, idx, index))
                if mat_name not in done:
                    done[mat_name] = write_material(bpy.data.materials[mat_name], put, opts, workdir, notes, materials,
                                                    textures, log)
                mat_paths.append(done[mat_name][1])
            data, box = build_model(xm, meshes, mat_paths)
            agree = verify_model(xm, data, meshes)
            info = dict(file=None, materials=mat_paths,
                        bounds=dict(min=[float(x) for x in box.min[:3]], max=[float(x) for x in box.max[:3]]),
                        radius=float(box.radius()), vertices=sum(len(m[0]) for m in meshes),
                        triangles=sum(len(m[2]) // 3 for m in meshes), ccw_agree=round(agree, 4), variant_of=None)
            # The base model's variant name (what make_catalog calls it): its materials' default variant, else "default".
            defaults = sorted({done[m][3] for m in grouped if done[m][3]})
            if len(defaults) > 1:
                notes.append("%s: its materials have different default variants %s; the base model is 'default'"
                             % (root.name, defaults))
            path = put("bgparts", model_name + ".mdl", data)
            models[path] = dict(info, file=files[path], piece=model_name,
                                variant=defaults[0] if len(defaults) == 1 else "default")
            log("model %s: %d meshes, %d vertices, %d triangles, CCW/normal agreement %.3f" % (
                path, len(meshes), info["vertices"], info["triangles"], agree))
            for index, mat_name in enumerate(grouped):
                for variant, variant_path in done[mat_name][2].items():
                    swapped = list(mat_paths)
                    swapped[index] = variant_path
                    vdata, _box = build_model(xm, meshes, swapped)
                    verify_model(xm, vdata, meshes)
                    vpath = put("bgparts", "%s_%s.mdl" % (model_name, variant), vdata)
                    models[vpath] = dict(info, file=files[vpath], materials=swapped, variant_of=path, piece=model_name,
                                         variant=variant)
                    log("model %s: variant '%s' of %s" % (vpath, variant, mat_name))
    finally:
        shutil.rmtree(workdir, ignore_errors=True)

    manifest = dict(prefix=prefix, files=dict(sorted(files.items())), models=models, materials=materials,
                    textures=textures, notes=notes,
                    conventions=dict(axes="game (x, y, z) = Blender (x, z, -y); origin = root object's origin",
                                     uv="game V = 1 - Blender V", tangent="bitangent, (b+1)*127.5, w 255 right-handed",
                                     normal_blue=normal_blue, normal_format=opts["normal_format"],
                                     max_texture=max_texture, variants_file=variants))
    os.makedirs(out_dir, exist_ok=True)
    with open(os.path.join(out_dir, "manifest.json"), "w", encoding="utf-8", newline="\n") as f:
        json.dump(manifest, f, indent=1)
    for note in notes:
        log("note: " + note)
    return manifest


def write_material(mat, put, opts, workdir, notes, materials, textures, log):
    """Write a material's textures, .mtrl and variant .mtrl files; returns (name, path, {variant: path}, default
    variant name or None). The default variant's colours go into the base .mtrl and get no file of their own."""
    name = game_name(mat.name)
    d, n, s, normal_scale = material_textures(mat, opts["normal_blue"], notes)
    config = opts["variants"].get(mat.name) or opts["variants"].get(name)
    if config is None:
        config = dict(default=None, variants=material_variants(mat), brighten=False, strength=1.0)

    def mean_linear():
        return srgb_to_lin(d[..., :3].reshape(-1, 3).astype(np.float64) / 255).mean(0)

    def peak_tint():
        return max((float((srgb_to_lin(np.asarray(v["target_srgb"])) / np.maximum(mean_lin, 1e-4)).max())
                    for v in config["variants"].values() if "target_srgb" in v), default=0.0)

    mean_lin, brightened = mean_linear(), 1.0
    if config["brighten"]:
        # Brighten the colour map (linear, clipped) until the strongest target needs a tint of at most 1; clipping
        # lowers the gain each pass, so a few passes are needed.
        source = srgb_to_lin(d[..., :3].astype(np.float64) / 255)
        for _ in range(8):
            peak = peak_tint()
            if peak <= 1.0:
                break
            brightened *= peak * 1.001
            d[..., :3] = np.round(lin_to_srgb(np.clip(source * brightened, 0, 1)) * 255)
            mean_lin = mean_linear()

    paths = []
    for suffix, pixels, fmt in (("d", d, "BC7" if (d[..., 3] < 255).any() else "BC1"), ("n", n, opts["normal_format"]),
                                ("s", s, "BC7" if (s[..., 3] < 255).any() else "BC1")):
        tex = compress(pixels, fmt, opts["texconv"], workdir, "%s_%s" % (name, suffix), opts["max_texture"])
        path = put("texture", "%s_%s.tex" % (name, suffix), tex)
        textures[path] = tex_info(tex)
        paths.append(path)
    diffuse, emissive = material_colours(mat, notes)
    colours = {v: variant_colours(spec, diffuse, emissive, mean_lin, config["strength"])
               for v, spec in config["variants"].items()}
    default = config["default"]
    if default:
        diffuse, emissive = colours[default]
    base = put("material", name + ".mtrl", write_mtrl(paths, diffuse, emissive, normal_scale))
    materials[base] = dict(textures=paths, diffuse=diffuse, emissive=emissive, normal_scale=normal_scale,
                           variant=default or "default",
                           baked_mean_srgb=[round(float(x), 4) for x in lin_to_srgb(mean_lin)])
    if brightened != 1.0:
        materials[base]["texture_brightened"] = round(brightened, 4)
        notes.append("material '%s': colour map brightened x%.3f (linear) so its tints stay near 1" % (mat.name, brightened))
    log("material %s: diffuse %s emissive %s, textures %s" % (
        base, diffuse, emissive, ", ".join("%s %dx%d %d mips" % (textures[p]["format"], textures[p]["width"],
                                                                  textures[p]["height"], textures[p]["mips"]) for p in paths)))
    variants = {}
    for variant, (vd, ve) in colours.items():
        if variant == default:
            continue
        vpath = put("material", "%s_%s.mtrl" % (name, variant), write_mtrl(paths, vd, ve, normal_scale))
        materials[vpath] = dict(textures=paths, diffuse=vd, emissive=ve, normal_scale=normal_scale, variant_of=base,
                                variant=variant)
        variants[variant] = vpath
        log("material %s: variant '%s' diffuse %s emissive %s" % (vpath, variant, vd, ve))
    over = sorted(v for v, (vd, _ve) in colours.items() if max(vd) > 1.0)
    if over:
        notes.append("material '%s': g_DiffuseColor above 1.0 for %s (whether bg.shpk clamps it is untested)"
                     % (mat.name, ", ".join(over)))
    return name, base, variants, default


def main(argv):
    parser = argparse.ArgumentParser(prog="export_bg.py", description=__doc__.split("\n\n")[0])
    parser.add_argument("--blend", help=".blend to open first (default: the file Blender was started with)")
    parser.add_argument("--out", required=True, help="output folder (bgparts/, material/, texture/, manifest.json)")
    parser.add_argument("--prefix", default=DEFAULT_PREFIX, help="game folder the files are served at")
    parser.add_argument("--collection", help="export only this collection (default: the whole scene)")
    parser.add_argument("--xivpy", default=DEFAULT_XIVPY, help="Instant Edit's Blender-Addon folder (holds xivpy)")
    parser.add_argument("--texconv", default=DEFAULT_TEXCONV, help="DirectXTex texconv.exe")
    parser.add_argument("--normal-blue", type=int, default=DEFAULT_NORMAL_BLUE,
                        help="constant for the _n blue channel (vanilla meaning unknown)")
    parser.add_argument("--variants", help="variants file (see variants.json); its materials ignore xiv_variants")
    parser.add_argument("--normal-format", choices=("bc1", "bc7"), default="bc7", help="_n compression")
    parser.add_argument("--max-texture", type=int, help="scale textures down so no side exceeds this many pixels")
    args = parser.parse_args(argv)
    variants = os.path.abspath(args.variants) if args.variants else None
    if args.blend:
        bpy.ops.wm.open_mainfile(filepath=os.path.abspath(args.blend))
    export(args.out, args.prefix, args.collection, args.xivpy, args.texconv, args.normal_blue, variants=variants,
           normal_format=args.normal_format, max_texture=args.max_texture)


if __name__ == "__main__":
    try:
        main(sys.argv[sys.argv.index("--") + 1:] if "--" in sys.argv else [])
    except ExportError as error:
        print("export_bg: " + str(error))
        sys.exit(1)
