"""Offline checks of export_bg.py in a headless Blender:
  blender-run.ps1 -Script test_export.py [-- --keep <dir>]

Exports five small objects and re-reads the files:
- custom: a quad with custom split normals tilted 0.3 toward +X: the exported normals must be those, in game space,
  and its corners must weld into 4 vertices.
- turned: a 2 m cube rotated 90 degrees about Z and scaled (2, 1, 0.5): bounds must be the turned, scaled box around
  its own origin, in game axes (x, z, -y).
- mirror: a quad with scale (-1, 1, 1): winding must stay CCW from outside and the tangent frame right.
- ngon: an octagon: triangulated into 6 triangles.
- solo (collection "only"): xiv_diffuse_color / xiv_emissive_color reach the .mtrl, image alpha makes _d BC7, a
  roughness map sets _s's size and G; exporting the collection alone writes only solo.
For every model: CCW winding agrees with the normals, and the tangent slot holds the vanilla barrel's convention
(the slot is -dP/dV of the file's UVs, w = 255 exactly where cross(dP/dU, dP/dV) . N < 0 in file UVs).
A 90,000-vertex grid must be refused (65,535 per mesh).
"""
import json
import math
import os
import shutil
import struct
import sys
import tempfile

import numpy as np
import bpy

sys.dont_write_bytecode = True  # no __pycache__ in the repo
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import export_bg as eb  # noqa: E402

failures = []


def check(cond, what):
    print(("ok   " if cond else "FAIL ") + what)
    if not cond:
        failures.append(what)


def quad(name, location, scale=(1, 1, 1)):
    mesh = bpy.data.meshes.new(name)
    mesh.from_pydata([(-0.5, -0.5, 0), (0.5, -0.5, 0), (0.5, 0.5, 0), (-0.5, 0.5, 0)], [], [(0, 1, 2, 3)])
    uv = mesh.uv_layers.new(name="UVMap")
    for li, (u, v) in enumerate(((0, 0), (1, 0), (1, 1), (0, 1))):
        uv.data[li].uv = (u, v)
    return add(name, mesh, location, scale)


def add(name, mesh, location, scale=(1, 1, 1), rotation=(0, 0, 0)):
    obj = bpy.data.objects.new(name, mesh)
    bpy.context.scene.collection.objects.link(obj)
    obj.location, obj.scale, obj.rotation_euler = location, scale, rotation
    obj.data.materials.append(bpy.data.materials["plain"])
    return obj


def decode(xm, path):
    model = xm.XIVModel.from_file(path)
    lod, buf = model.lods[0], model.buffers
    out = []
    for mesh in model.meshes[:lod.mesh_count]:
        n = mesh.vertex_count
        s0 = np.frombuffer(buf, "<f2", n * 4, lod.vertex_data_offset + mesh.vertex_buffer_offset[0]).reshape(n, 4)
        s1 = np.frombuffer(buf, eb.STREAM1, n, lod.vertex_data_offset + mesh.vertex_buffer_offset[1])
        idx = np.frombuffer(buf, "<u2", mesh.idx_count, lod.idx_data_offset + mesh.start_idx * 2).reshape(-1, 3)
        out.append((s0[:, :3].astype(np.float64), s1, idx.astype(np.int64)))
    return model, out


def mtrl_constants(data):
    """{constant id: values} of a .mtrl."""
    _ver, _size, dataset, strings, _shader, tex, uv, colour, extra = struct.unpack_from("<IHHHHBBBB", data, 0)
    q = 16 + 4 * (tex + uv + colour) + strings + extra + dataset
    values, keys, count, samplers = struct.unpack_from("<HHHH", data, q)
    q += 12 + 8 * keys
    block = q + 8 * count + 12 * samplers
    out = {}
    for i in range(count):
        cid, off, size = struct.unpack_from("<IHH", data, q + 8 * i)
        out[cid] = struct.unpack_from("<%df" % (size // 4), data, block + off)
    return out


def frame_checks(name, meshes):
    for pos, s1, tri in meshes:
        nrm = s1["normal"][:, :3].astype(np.float64)
        uv = s1["uv"].astype(np.float64)
        stored = eb.normalise(s1["tangent"][:, :3].astype(np.float64) / 127.5 - 1)
        e1, e2 = pos[tri[:, 1]] - pos[tri[:, 0]], pos[tri[:, 2]] - pos[tri[:, 0]]
        d1, d2 = uv[tri[:, 1]] - uv[tri[:, 0]], uv[tri[:, 2]] - uv[tri[:, 0]]
        det = d1[:, 0] * d2[:, 1] - d2[:, 0] * d1[:, 1]
        dpdu = eb.normalise((d2[:, 1:2] * e1 - d1[:, 1:2] * e2) / det[:, None])
        dpdv = eb.normalise((d1[:, 0:1] * e2 - d2[:, 0:1] * e1) / det[:, None])
        face = np.cross(e1, e2)
        check(((face * nrm[tri].sum(1)).sum(1) > 0).all(), "%s: CCW winding agrees with the normals" % name)
        dots = (stored[tri[:, 0]] * -dpdv).sum(1)
        check(dots.min() > 0.98, "%s: tangent slot = -dP/dV(file) (min dot %.3f)" % (name, dots.min()))
        hand = (np.cross(dpdu, dpdv) * nrm[tri[:, 0]]).sum(1) < 0
        w = s1["tangent"][tri[:, 0], 3]
        check(((w == 255) == hand).all(), "%s: w = 255 exactly where cross(dP/dU, dP/dV).N < 0" % name)


def main(argv):
    keep = argv[argv.index("--keep") + 1] if "--keep" in argv else None
    bpy.ops.wm.read_factory_settings(use_empty=True)
    mat = bpy.data.materials.new("plain")
    if not mat.node_tree:
        mat.use_nodes = True

    tilted = np.array((0.3, 0.0, 1.0)) / np.linalg.norm((0.3, 0.0, 1.0))
    custom = quad("custom", (0, 0, 0))
    custom.data.normals_split_custom_set([tuple(tilted)] * 4)

    bpy.ops.mesh.primitive_cube_add(size=2, location=(5, 0, 0), rotation=(0, 0, math.pi / 2), scale=(2, 1, 0.5))
    turned = bpy.context.active_object
    turned.name = "turned"
    turned.data.materials.append(mat)

    quad("mirror", (10, 0, 0), scale=(-1, 1, 1))

    bpy.ops.mesh.primitive_circle_add(vertices=8, radius=0.5, fill_type="NGON", location=(15, 0, 0))
    ngon = bpy.context.active_object
    ngon.name = "ngon"
    ngon.data.materials.append(mat)

    # "solo", in its own collection, with a material that uses the custom properties, image alpha and a roughness map.
    only = bpy.data.collections.new("only")
    bpy.context.scene.collection.children.link(only)
    props = bpy.data.materials.new("props")
    if not props.node_tree:
        props.use_nodes = True
    props["xiv_diffuse_color"] = (0.5, 0.25, 1.0)
    props["xiv_emissive_color"] = (0.1, 0.2, 0.3)
    bsdf = next(n for n in props.node_tree.nodes if n.type == "BSDF_PRINCIPLED")
    colour = bpy.data.images.new("alpha_img", 8, 8, alpha=True)
    colour.pixels.foreach_set(np.tile([0.5, 0.5, 0.5, 0.25], 64).astype(np.float32))
    rough = bpy.data.images.new("rough_img", 16, 8, alpha=True)
    rough.colorspace_settings.name = "Non-Color"
    rough.pixels.foreach_set(np.tile([64 / 255, 0, 0, 1], 128).astype(np.float32))
    nodes, links = props.node_tree.nodes, props.node_tree.links
    node = nodes.new("ShaderNodeTexImage")
    node.image = colour
    links.new(node.outputs["Color"], bsdf.inputs["Base Color"])
    links.new(node.outputs["Alpha"], bsdf.inputs["Alpha"])
    node = nodes.new("ShaderNodeTexImage")
    node.image = rough
    links.new(node.outputs["Color"], bsdf.inputs["Roughness"])
    solo = quad("solo", (20, 0, 0))
    bpy.context.scene.collection.objects.unlink(solo)
    only.objects.link(solo)
    solo.data.materials[0] = props

    out = keep or tempfile.mkdtemp(prefix="test_export_bg_")
    try:
        manifest = eb.export(out, prefix="bg/test/studio")
        xm = eb.load_xivpy(eb.DEFAULT_XIVPY)
        models = {os.path.basename(p)[:-4]: os.path.join(out, info["file"]) for p, info in manifest["models"].items()}
        check(sorted(models) == ["custom", "mirror", "ngon", "solo", "turned"], "five models: %s" % sorted(models))

        _m, meshes = decode(xm, models["custom"])
        want = eb.to_game(tilted[None, :])[0]
        got = meshes[0][1]["normal"][:, :3].astype(np.float64)
        check(np.abs(got - want).max() < 2e-3, "custom: normals are the custom split normals %s (max error %.4f)"
              % (np.round(want, 3), np.abs(got - want).max()))
        check(len(got) == 4, "custom: the quad's corners weld into 4 vertices (got %d)" % len(got))

        textures = manifest["textures"]
        check(textures["bg/test/studio/texture/props_d.tex"]["format"] == "BC7", "solo: _d with alpha is BC7")
        s = textures["bg/test/studio/texture/props_s.tex"]
        check((s["width"], s["height"], s["format"]) == (16, 8, "BC1"), "solo: _s takes the roughness map's size (%s)"
              % json.dumps(s))
        notes = []
        d, _n, s, _scale = eb.material_textures(props, 128, notes)
        check((d[..., 3] == 64).all() and (s[..., 1] == 191).all() and (s[..., 0] == 128).all() and (s[..., 2] == 0).all(),
              "solo: _d alpha from the image (%d), _s G = 255 - roughness (%d), R = specular 0.5 (%d), B = 0"
              % (d[0, 0, 3], s[0, 0, 1], s[0, 0, 0]))
        with open(os.path.join(out, manifest["files"]["bg/test/studio/material/props.mtrl"]), "rb") as f:
            consts = mtrl_constants(f.read())
        check(np.allclose(consts[eb.G_DIFFUSE_COLOR], (0.5, 0.25, 1.0)) and np.allclose(consts[eb.G_EMISSIVE_COLOR],
              (0.1, 0.2, 0.3)), "solo: xiv_diffuse_color / xiv_emissive_color in the .mtrl (%s, %s)"
              % (consts[eb.G_DIFFUSE_COLOR], consts[eb.G_EMISSIVE_COLOR]))

        only_out = os.path.join(out, "only")
        only_manifest = eb.export(only_out, prefix="bg/test/only", collection="only")
        check(list(only_manifest["models"]) == ["bg/test/only/bgparts/solo.mdl"], "--collection: only %s"
              % list(only_manifest["models"]))

        # A variants file: default "a" (a target colour) in the base files, "b" (emissive_colour x strength) as files.
        variants_path = os.path.join(out, "variants.json")
        with open(variants_path, "w", encoding="utf-8") as f:
            json.dump({"emissive_strength": 2.0, "materials": {"props": {"default": "a", "variants": {
                "a": {"target_srgb": [0.25, 0.5, 1.0]}, "b": {"emissive_colour": [1.0, 0.5, 0.0]}}}}}, f)
        var_out = os.path.join(out, "var")
        vm = eb.export(var_out, prefix="bg/test/var", collection="only", variants=variants_path, normal_format="bc1",
                       max_texture=4)
        base, other = vm["models"]["bg/test/var/bgparts/solo.mdl"], vm["models"].get("bg/test/var/bgparts/solo_b.mdl", {})
        check((base.get("piece"), base.get("variant"), other.get("piece"), other.get("variant"), other.get("variant_of"))
              == ("solo", "a", "solo", "b", "bg/test/var/bgparts/solo.mdl"),
              "variants file: base model is variant 'a', solo_b.mdl is 'b' of it")
        check("bg/test/var/material/props_a.mtrl" not in vm["files"], "variants file: the default variant has no file")
        mean = eb.srgb_to_lin(d[..., :3].reshape(-1, 3) / 255).mean(0)  # d: props' colour map, read above
        want = eb.srgb_to_lin(np.array([0.25, 0.5, 1.0])) / mean
        with open(os.path.join(var_out, vm["files"]["bg/test/var/material/props.mtrl"]), "rb") as f:
            base_consts = mtrl_constants(f.read())
        with open(os.path.join(var_out, vm["files"]["bg/test/var/material/props_b.mtrl"]), "rb") as f:
            b_consts = mtrl_constants(f.read())
        check(np.allclose(base_consts[eb.G_DIFFUSE_COLOR], want, atol=1e-4)
              and np.allclose(b_consts[eb.G_EMISSIVE_COLOR], (2.0, 1.0, 0.0)),
              "variants file: tint %s = target / baked mean, lit emissive %s"
              % (np.round(base_consts[eb.G_DIFFUSE_COLOR], 4), b_consts[eb.G_EMISSIVE_COLOR]))
        n, dtex = vm["textures"]["bg/test/var/texture/props_n.tex"], vm["textures"]["bg/test/var/texture/props_d.tex"]
        check(n["format"] == "BC1" and (dtex["width"], dtex["height"]) == (4, 4),
              "--normal-format bc1 (%s), --max-texture 4 (_d %dx%d)" % (n["format"], dtex["width"], dtex["height"]))
        check(any("_n is a flat 4x4 placeholder" in note for note in vm["notes"]), "placeholder textures are noted")

        big = bpy.data.collections.new("big")
        bpy.context.scene.collection.children.link(big)
        bpy.ops.mesh.primitive_grid_add(x_subdivisions=300, y_subdivisions=300, size=2)
        grid = bpy.context.active_object
        bpy.context.scene.collection.objects.unlink(grid)
        big.objects.link(grid)
        grid.data.materials.append(mat)
        try:
            eb.export(os.path.join(out, "big"), prefix="bg/test/big", collection="big")
            check(False, "a %d-vertex mesh is refused" % len(grid.data.vertices))
        except eb.ExportError as error:
            check("at most 65535" in str(error), "a %d-vertex mesh is refused: %s" % (len(grid.data.vertices), error))

        model, meshes = decode(xm, models["turned"])
        box = np.array([model.bounding_box.min[:3], model.bounding_box.max[:3]])
        check(np.abs(box - [[-1, -0.5, -2], [1, 0.5, 2]]).max() < 2e-3, "turned: bounds %s" % box.tolist())
        check(abs(model.mesh_header.radius - math.sqrt(1 + 0.25 + 4)) < 1e-3, "turned: radius %.4f"
              % model.mesh_header.radius)

        _m, meshes = decode(xm, models["ngon"])
        check(len(meshes[0][2]) == 6, "ngon: 6 triangles (got %d)" % len(meshes[0][2]))

        for name in ("custom", "turned", "mirror", "ngon"):
            frame_checks(name, decode(xm, models[name])[1])

        tex = manifest["textures"]["bg/test/studio/texture/plain_n.tex"]
        check(tex["format"] == "BC7" and tex["mips"] == 3, "plain_n.tex: %s" % json.dumps(tex))
    finally:
        if not keep:
            shutil.rmtree(out, ignore_errors=True)
    print("%d failures" % len(failures))
    if failures:
        sys.exit(1)


if __name__ == "__main__":
    main(sys.argv[sys.argv.index("--") + 1:] if "--" in sys.argv else [])
