# Studio set: bgparts exporter

Dev-time tools that turn clean Blender meshes (rigid props, no bones) into FFXIV **bgparts** files that load as
BgObjects: `.mdl`, a `bg.shpk` `.mtrl` and BC-compressed `.tex` files. Not part of the plugin build.

| File | What |
|---|---|
| `export_bg.py` | the exporter (runs inside Blender) |
| `calib_prop.py` | builds the calibration prop and exports it |
| `test_export.py` | offline checks of the exporter (custom normals, transforms, mirroring, n-gons, tangent convention, variants, options) |
| `variants.json` | the studio set's material variants (backdrop colours, diffuser lit/unlit) |

Needs Instant Edit's xivpy (`--xivpy`, default `E:\FFXIVmods\VSC Projects\Instant Edit\Blender-Addon`; Magic Fit's
vendored copy crashes on bg models) and DirectXTex `texconv.exe` (`--texconv`, default TexTools' copy). Always run
Blender through `blender-run.ps1` (throwaway profile), never the user's open Blender.

```powershell
$run = "$env:USERPROFILE\.claude\hooks\blender-run.ps1"
& $run -Script tools\studio-set\export_bg.py -- --blend set.blend --out <dir> [--prefix bg/ffxiv/zzz_instantpose/studio] [--collection Set]
& $run -Script tools\studio-set\calib_prop.py -- --out <dir> [--save-blend <dir>\calib.blend] [--separate]
& $run -Script tools\studio-set\test_export.py
```

## What gets exported

- Every object without a parent in scope (the scene, or `--collection`) is one model, `bgparts/<name>.mdl`. Mesh
  children are merged into it. Objects with "Disable in Renders" are skipped.
- One mesh per material, written as `material/<material>.mtrl`, with textures `texture/<material>_{d,n,s}.tex`.
  Names are lower-cased and anything other than `a-z 0-9 _` becomes `_`.
- Material inputs are read from the Principled BSDF. Only an Image Texture node linked straight into a socket counts;
  anything else falls back to the socket's value and leaves a note in the manifest.
  - Base Color: the image, or the colour. Alpha is kept only when Alpha is linked to the same image's Alpha output.
  - Normal: a Normal Map node (tangent space) fed by an image. Its Strength goes into `g_NormalScale`.
  - Specular IOR Level and Roughness make the `_s` texture (see below). Metallic is ignored.
  - Emission Color x Emission Strength (linear) goes into `g_EmissiveColor`.
- Custom properties on the material:
  - `xiv_diffuse_color` sets `g_DiffuseColor` (default 1, 1, 1).
  - `xiv_emissive_color` overrides the emission.
  - `xiv_specular_image` names an image used as `_s` as it is.
  - `xiv_variants` is a dict or JSON text such as `{"white": {"diffuse": [1,1,1]}, "black": {"diffuse": [0.05,0.05,0.05]}}`.
    Each variant writes `material/<material>_<variant>.mtrl`, sharing the textures, and
    `bgparts/<model>_<variant>.mdl` for every model that uses the material. Each variant has its own game path.
- Variants file, `--variants variants.json`. A material listed there ignores its `xiv_variants`. The format is
  described in the file's `_about`.
  - `target_srgb`: the exporter measures the baked colour map's linear mean per channel and writes
    tint = target (linear) / mean. Other keys: `diffuse`, `emissive` (raw), `emissive_colour` (times
    `emissive_strength`).
  - `default` names the variant the base `.mtrl`/`.mdl` carry. It gets no file of its own.
  - `brighten_texture` scales the colour map up instead of tinting above 1.0.
  - The checked-in file holds the backdrop palette for mat_paper and mat_plaster (default white,
    `brighten_texture` on, so no tint exceeds 1.0).
  - It also holds the diffuser's `lit`: `emissive_colour` (1.0, 0.875, 0.719) times `emissive_strength` 0.7, which
    gives (0.7, 0.61, 0.50). The default is `unlit`. The first guess, 1.6 (1.6, 1.4, 1.15), read solid white with a
    wide bloom head-on at night in game (2026-12-14), so it was lowered.
- Every model in the manifest has `piece` (the base model's name) and `variant`. Base models take their materials'
  default variant name, else `default`; variant models also have `variant_of`. These are the fields
  `make_catalog.py` reads.
  - A layout variant name that no model has (for example `white_toward_subject` on ip_vflat, `silver` on
    ip_reflector) falls back to the piece's base model in `make_catalog.py`, with a note. With `--strict` it stops the script.
- `--normal-format bc1|bc7` (default bc7) and `--max-texture <px>` (scale down, aspect kept, sides a multiple of 4).
- Limits:
  - 65,535 vertices per mesh. The exporter stops and asks you to split the object; it does not split meshes itself.
    Corners weld into one vertex when position, UV and handedness are equal and normal and bitangent agree to 1/64
    (about 1 degree); the first corner's values are kept.
  - xivpy's 10 materials per model.
- `manifest.json` holds:
  - `files`: game path -> path relative to the output folder, for a Penumbra temp mod.
  - Per model: bounds, radius, vertex and triangle counts, materials, variants.
  - Per material: colours. Per texture: format, size, mips. Also the notes.
- The exporter re-reads every model it writes and checks that the buffers are exactly what it packed.

## Conventions and evidence

| Topic | Choice | Evidence |
|---|---|---|
| Axes | game (x, y, z) = Blender (x, z, -y). Blender up (+Z) is game up (+Y); Blender front (-Y, where the viewer stands) is game +Z. A rotation, so winding and handedness carry over. | Instant Edit's `io/model/com/space.py` `blend_to_xiv_space`, the mapping its MDL import and export use. |
| Origin | Blender world space minus the root object's world position: rotation and scale are applied, translation is not. Normals use the inverse transpose. A mirrored (negative) scale reverses the winding and flips the handedness. | `test_export.py`: a rotated and scaled cube's bounds, and a mirrored quad. |
| Winding | CCW from outside, as Blender. | Vanilla bg models are CCW (vault note "Bgparts Models and Materials"). Exported calib model: 100% of triangles agree with their normals. |
| Normals | Blender corner normals, custom split normals included. Triangulated by a temporary Triangulate modifier with Keep Normals on; without it Blender 5.2 loses custom normals (measured). | `test_export.py` "custom" quad. |
| UV | one UV map (the render one). Game V = 1 - Blender V. `.tex` rows run top-down, so the texture lands on the faces as Blender shows it. | Instant Edit `exp/accessors.py` `get_uvs`. |
| Tangent slot | holds Blender's **bitangent** (dP/dV with V up), bytes `(b + 1) * 127.5`. w = 255 for a right-handed frame (`bitangent_sign` +1), 0 for a mirrored one. | Vanilla barrel `f1t0_a0_taru1.mdl`: the slot has dot -0.989 with dP/dV of the file UVs, and 0.001 with dP/dU. w = 255 on exactly the triangles whose (dP/dU, dP/dV_file, N) frame is left-handed (832 of 928). Same as Instant Edit's exporter (`streams.py`). Exported files pass the same test. |
| Vertex layout | stream 0 position HALF4 (w = 1), stride 8; stream 1 normal HALF4 (w = 0), tangent NBYTE4, UV HALF2, stride 16. One declaration per mesh. Per mesh, stream 0 then stream 1, meshes back to back. Indices u16, mesh-local, `start_idx` cumulative. | Barrel and 252 of 276 furniture models; multi-mesh layout from `fun_b0_m0002/0007/0010`. |
| Model fields | v6, 1 LOD, no bones or submeshes, bone table 255, flags1 0x04, index streaming, clip distance 6400, LOD ranges 0. Bounds from the half-precision positions. Radius = length of the largest absolute coordinate per axis. | The from-scratch `ip_cube` with these fields rendered in game. Radius formula matches vanilla furniture exactly. |
| Material | `bg.shpk` laid out like the barrel's material: no keys, flags 0x0D, samplers ColorMap0/NormalMap0/SpecularMap0 (flags 0x000F8340), 18 constants with the barrel's values, uv set `map1`, colour set `colorSet1`. | `write_mtrl` given the barrel's texture paths rebuilds the vanilla 640-byte barrel material byte for byte. |

## Textures

| Map | Format | Channels |
|---|---|---|
| `_d` | BC1, or BC7 when any alpha < 255 | sRGB colour as stored in the image |
| `_n` | BC7 | R, G = normal X, Y in OpenGL convention (green up, Blender's convention). B = a constant, `--normal-blue` (default 128). A = 255. |
| `_s` | BC1, or BC7 when any alpha < 255 | R = Specular IOR Level and G = 1 - Roughness (guesses). **B = 0**: blue renders the surface black in game. A = 255. `xiv_specular_image` bypasses this. |

- All maps get a full mip chain, from texconv `-m 0 -sepalpha`.
- texconv makes no colour conversion: the bytes go in and come out as UNORM.
- The DDS is re-headed as a `.tex`: attribute 0x00800000, LOD table 0/1/2 like vanilla, contiguous mip offsets.
- Constant inputs become 4x4 textures.
- Why these formats:
  - Vanilla bg `_n` use BC1 (837) or BC7 (75), never BC5.
  - `bg.shpk` reads the `_n` blue channel in half its default-key pixel shaders, and BC5 would drop it.
  - BC7 keeps all four channels with better quality than BC1.
  - The `_n` green direction is the vault's curl test on vanilla bg normal maps: green up in 44 of 56.
  - Vanilla `_n` blue is not the normal's Z: its median on flat areas is 103, with quartiles 76 to 120.
  - Vanilla `_s` uses BC1 (746) or BC7 (166).
  - `bg.shpk`'s default-key main pass samples `_s` as rgba, `_n` as rg or rgb, `_d` as rgb (scan of the sample
    instructions in its 3,850 pixel shaders).

## Calibration prop (`calib_prop.py`)

One model, `bgparts/ip_calib.mdl` (3 meshes). Its origin is on the ground under the middle of the L's base. Seen
from the front (Blender -Y, game +Z):

- **L** (`ip_calib_l`):
  - About 1 m wide and 1 m tall, 0.5 m deep. The tall arm is on the **left** (Blender -X).
  - Faces labelled FRONT, LEFT, TOP (and BACK, RIGHT, BOTTOM, INNER), each with its own background colour. Text
    reads unmirrored from outside.
  - A big red arrow on the low top face points to the front.
  - The arm's front face has a **raised ring** in the normal map only. The ring's top edge should catch light from
    above.
- **Spec box** (`ip_calib_spec`, 0.3 m, at Blender x 0.65 to 0.95):
  - Its `_s` has four quadrants: R only top left, G only top right, B only bottom left, A only bottom right. The
    colour map labels them.
- **Glow box** (`ip_calib_glow`, 0.3 m, at Blender x 1.05 to 1.35): `g_EmissiveColor` (2.0, 1.0, 0.2).
- **Variant** `red`: `material/ip_calib_l_red.mtrl` (`g_DiffuseColor` 1.0, 0.2, 0.2) and `bgparts/ip_calib_red.mdl`.
- `--separate` leaves the boxes unparented, which gives three single-mesh models (`ip_calib`, `ip_calib_glow`,
  `ip_calib_spec`). Use it if the three-mesh model fails to load, and serve it under another `--prefix`.

## In-game results (calibration prop, 2026-12-14)

- Passed:
  - **Axes:** the FRONT face is toward +Z, the tall arm is on the viewer's left, the arrow points to the front.
  - **UV:** the text is unmirrored.
  - **Normal map:** the ring reads as raised and its highlight follows the light, so the tangent slot and green-up
    are right.
  - **Models:** the three-mesh, three-material model loads. The 13 pieces of the real round-2 set loaded and look
    right.
  - **g_DiffuseColor:** multiplies the colour map.
  - **g_EmissiveColor:** (2, 1, 0.2) glows strongly, with a near-white core and an orange bloom at night. It is
    clearly visible in daylight shade.
- `_s`: the B quadrant renders pure black on every face in every light. R, G and A look alike, light grey within
  about 15%.

## Still open

- What `_s` R, G and A do. The R and G packing is still a guess.
- What the `_n` blue channel means, and whether 128 is neutral.
- The right emissive strength for the diffusers (0.7 not yet seen in game).
- Whether `bg.shpk` clamps `g_DiffuseColor` above 1.0. `brighten_texture` avoids the question for the backdrops.
- Whether BC1 normals (`--normal-format bc1`, as vanilla mostly uses) look good enough.
- Whether `g_NormalScale` scales the normal map in `bg.shpk`.