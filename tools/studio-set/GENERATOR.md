# Instant Pose — Modular Photo-Studio Prop Set

Headless Blender 5.2+ generator for an original, modular photo-studio prop set intended for spawning around posed characters in FFXIV GPose.

## Usage

```powershell
blender --background --factory-startup --python tools/studio-set/build_studio.py -- --out <output_folder>
```

Outputs written to `<output_folder>`:
- `studio_set.blend` — 27 modular mesh objects, one collection per piece (`ip_*`), identity transforms, world-scaled seamless tiling UVs (for repeating materials) and non-overlapping `[0, 1]` atlas UVs (for hero/accent atlases), custom split normals, clean Principled BSDF materials wired to the baked PNGs via relative `//textures/...` paths.
- `textures/*.png` — Baked PBR textures (`<mat>_color.png`, `<mat>_normal.png`, `<mat>_rough.png`, `<mat>_metal.png`; `mat_diffuser_color.png` only for the diffuser).
- `layouts.json` — Preset studio arrangements plus local-space and world-space light anchors.
- Final stdout line: `STUDIO_REPORT <json>` with per-piece mesh inspection stats, per-layout vertex/tri/light totals, and baked texture payload size.

## Coordinate & Origin Conventions

- **Units**: Metres (`1 BU = 1 m = 1 game unit`). Reference standing character is `1.5–2.1 m` tall (`1.70 m` nominal, chest height `1.30 m`).
- **Axes**: Blender `+Z` up, floor at `Z = 0`. The subject stands at `(0, 0, 0)` facing `-Y` (viewer/camera side). Backdrops sit behind the subject on `+Y`.
- **Piece origins**: Every prop has its origin at the centre of its floor contact footprint (`z = 0`, `bbox_min[2] = 0.0`) and identity `matrix_world`.
  - Exception (split room pieces): `ip_room_floor`, `ip_room_wall_back`, `ip_room_wall_left`, `ip_room_wall_right`, and `ip_room_ceiling_rig` use the piece's own centre at floor level (`z = 0`), positioned by `layouts.json` to assemble the studio room.
- **Canonical front (`yaw_degrees = 0`)**: Every directional prop (backdrops, lights, camera, V-flat white side, reflector silver side, flag, backdrop rack) faces `-Y`. Positive `yaw_degrees` rotates counter-clockwise around `+Z`.

---

## Modular Piece List (27 pieces)

### Backdrops
| Piece | Approx. Size (X × Y × Z, m) | Notes |
| --- | --- | --- |
| `ip_sweep_paper` | `7.31 × 4.54 × 3.70` | `6.0 m` wide × `3.62 m` tall seamless paper sheet (`4.0 m` floor run, `0.90 m` smooth cove radius, thin `1.2 mm` sheet thickness) on free-standing dual heavy background stands + telescoping crossbar. |
| `ip_cyc` | `8.00 × 5.00 × 4.00` | Infinity cyclorama wall with `0.85 m` floor cove (`1.2 mm` thin floor sheet) and **curved vertical corners (`1.15 m` radius) on both left and right sides**, plus `0.14 m` solid architectural outer shell. |

### Lights & Stands
| Piece | Approx. Size (X × Y × Z, m) | Notes |
| --- | --- | --- |
| `ip_stand_light` | `0.75 × 0.65 × 1.96` | Standalone 3-section adjustable light stand with chrome 5/8" baby pin. |
| `ip_softbox_rect` | `0.78 × 0.85 × 2.47` | `0.60 × 0.90 m` rectangular portrait softbox + monolight strobe on light stand; pitched `-14°` downward. |
| `ip_softbox_octa` | `1.20 × 2.55 × 2.95` | `1.20 m` deep parabolic 8-rib octabox on heavy boom arm stand with rear dual cast counterweights; pitched `-24°` downward. Floor footprint (stand legs) centred at `(0, 0, 0)`. |
| `ip_stripbox` | `0.75 × 0.78 × 2.45` | `0.30 × 1.40 m` tall narrow rim/kicker stripbox with recessed horizontal spill louvers on light stand; pitched `-10°` downward. |
| `ip_beauty_dish` | `0.76 × 0.75 × 2.30` | `0.56 m` (22") parabolic beauty dish with center deflector disc on chrome standoffs and removable front cross-blade louver grid on light stand; pitched `-18°` downward. |
| `ip_fresnel` | `0.76 × 0.72 × 2.25` | Ribbed cinema Fresnel spotlight with stepped concentric lens and 4-leaf flared barn doors on a classic staggered-leg chrome C-stand base; pitched `-17°` downward. |

### Light Modifiers
| Piece | Approx. Size (X × Y × Z, m) | Notes |
| --- | --- | --- |
| `ip_vflat` | `1.92 × 0.75 × 2.40` | Two hinged `1.20 × 2.40 m` foamcore boards opened to `105°`. White bounce faces `-Y` inside the V; black negative-fill faces `+Y` outside (rotate `180°` to switch). |
| `ip_reflector` | `1.12 × 0.70 × 1.82` | `1.10 m` round 5-in-1 reflector on telescopic stand holder arm, pitched `+12°` upward. Silver face toward `-Y`, warm gold face toward `+Y`. |
| `ip_flag` | `1.47 × 0.75 × 2.13` | `0.60 × 0.90 m` matte-black duvetyne solid flag in 3-sided steel wire frame on a chrome C-stand + gobo grip arm. |

### Seating & Posing Furniture
| Piece | Approx. Size (X × Y × Z, m) | Notes |
| --- | --- | --- |
| `ip_apple_box_full` | `0.508 × 0.305 × 0.203` | Standard 20 × 12 × 8 in birch plywood full apple box with oval end handle cutouts & internal center brace. |
| `ip_apple_box_half` | `0.508 × 0.305 × 0.102` | Standard 20 × 12 × 4 in birch half apple box with oval end handle cutouts & center brace. |
| `ip_apple_box_quarter` | `0.508 × 0.305 × 0.051` | Standard 20 × 12 × 2 in birch quarter apple box with chamfered frame & recessed edge seam. |
| `ip_posing_stool` | `0.52 × 0.50 × 0.64` | Adjustable studio posing stool (5-star base, chrome gas-lift piston & footrest ring, height lever, `0.36 m` padded cushion). |
| `ip_posing_cube` | `0.45 × 0.45 × 0.45` | Chamfered Baltic birch posing cube with subtle recessed shadow plinth. |
| `ip_posing_bench` | `1.20 × 0.42 × 0.46` | Minimalist solid birch top slab on matte-black trapezoid steel sled legs. |

### Camera Gear & Studio Dressing
| Piece | Approx. Size (X × Y × Z, m) | Notes |
| --- | --- | --- |
| `ip_camera_tripod` | `0.81 × 0.77 × 1.43` | Pro mirrorless/DSLR body + 24–70mm zoom lens + 4-petal lens hood on fluid-head tripod (lens faces `-Y`, pan handle points `+Y`; `2,310` tris, far below the 8k target). |
| `ip_backdrop_rack` | `0.72 × 0.40 × 2.78` | Matte-black steel leaning rack holding 3 extra wrapped seamless paper rolls (chroma green, slate blue, terracotta) tilted `4°` toward `+Y`. |
| `ip_sandbag` | `0.46 × 0.23 × 0.128` | Dual-pouch nylon saddlebag counterweight shaped with a `0.055 m` arched bridge to drape cleanly across low horizontal stand spreaders and C-stand legs with zero clipping. |
| `ip_cable_floor` | `1.87 × 0.91 × 0.035` | ~2.6 m snaking rubber studio power cable with a relaxed slack coil (clearing its single crossing) and molded plug boots. |
| `ip_gaffer_mark` | `0.23 × 0.23 × 0.0032` | Crossed yellow gaffer-tape "X" subject mark (`z = 0.000..0.0032 m`, peeking `2 mm` proud above the `1.2 mm` sweep/cyc floor to avoid z-fighting). |

### Split Room Shell (assembles a `9.6 × 9.2 × 4.0 m` open-front studio)
| Piece | Approx. Size (X × Y × Z, m) | Notes |
| --- | --- | --- |
| `ip_room_floor` | `4.80 × 4.60 × 0.00` | Polished concrete studio floor tile; tiled `2 × 2` in `Full studio`. |
| `ip_room_wall_back` | `4.80 × 0.20 × 4.00` | Solid matte grey back wall segment with black baseboard & pilaster; tiled `2 ×` along `+Y`. |
| `ip_room_wall_left` | `0.20 × 4.60 × 4.00` | Solid side wall segment with baseboard, pilaster & dual electrical outlet box; tiled `2 ×` on `-X` and reused rotated `180°` on back half of `+X`. |
| `ip_room_wall_right` | `0.20 × 4.60 × 4.00` | Side wall segment with framed birch studio access door (`1.04 × 2.18 m`, black steel jamb, chrome lever handles); placed on front half of `+X`. |
| `ip_room_ceiling_rig` | `4.80 × 4.60 × 0.26` | Ceiling acoustic slab + structural beams + suspended matte-black lighting pipe grid (`z = 3.74..4.00 m`, origin at floor level `z = 0`); tiled `2 × 2`. |

---

## Half-Float 4 m Vertex Distance Audit

FFXIV stores mesh vertex positions as IEEE-754 half-floats **per coordinate axis** (`x`, `y`, `z`), where precision steps jump from `~1.95 mm` (`2..4 m`) to `~3.91 mm` (`4..8 m`).

- **Per-axis `max(|x|, |y|, |z|)`**: **Every one of the 27 pieces stays strictly at or under `4.00 m` per axis!**
  - `ip_sweep_paper`: max `|x| = 3.66 m`, `|y| = 2.29 m`, `|z| = 3.70 m` (all `< 4.0 m`).
  - `ip_cyc`: max `|x| = 4.00 m`, `|y| = 2.50 m`, `|z| = 4.00 m` (exactly at the `4.0 m` boundary).
  - `ip_room_floor`: max `|x| = 2.40 m`, `|y| = 2.30 m`, `|z| = 0.00 m`.
  - `ip_room_wall_back`, `ip_room_wall_left`, `ip_room_wall_right`, `ip_room_ceiling_rig`: max `|x|, |y| <= 2.40 m`, max `|z| = 4.00 m`.
- **3D Euclidean distance from piece origin (`sqrt(x² + y² + z²)`)**: Because height sits in `[0, 4.0 m]` while floor origins are at `z = 0`, upper outer corners exceed `4.0 m` Euclidean distance on 6 pieces (measured directly from final meshes):
  - `ip_cyc`: `5.84 m` max (curved vertical corners keep it well inside the `6.18 m` bbox corner).
  - `ip_sweep_paper`: `5.25 m` max (at the top of the outer background stands).
  - `ip_room_ceiling_rig`: `5.20 m` max (at `(±2.40, ±2.30, 4.00)`).
  - `ip_room_wall_back`: `4.67 m` max; `ip_room_wall_left` / `ip_room_wall_right`: `4.62 m` max.
  - All other 21 pieces are under `3.4 m` in both per-axis and Euclidean distance.

---

## Materials & Baked Textures (13 materials)

All materials except `mat_diffuser` bake 4 separate PNG files into `<out>/textures/`:
- `<mat>_color.png` — sRGB Base Color
- `<mat>_normal.png` — Non-Color OpenGL tangent-space normal map (`+X`, `+Y`, `+Z`)
- `<mat>_rough.png` — Non-Color greyscale Roughness (unpacked; the game exporter handles channel packing)
- `<mat>_metal.png` — Non-Color greyscale Metallic (unpacked; `1.0` for bare chrome/metal and reflective lamé, `0.0` for dielectrics including powder-coated black metal)

Repeating studio materials use **4D torus-mapped periodic noise** and exact integer-cycle waves so every tile wraps seamlessly in colour, normal, and roughness, paired with non-mirrored world-scaled UVs (`>= 400 px/m` effective on floors, walls, backdrops, and props).

| Material | Res | Tile Size | Effective Density | Metal | Role & Special Notes |
| --- | --- | --- | --- | --- | --- |
| `mat_paper` | `512` | `1.0 m` | `512 px/m` | `0.0` | `ip_sweep_paper` paper sheet & roll only. Neutral light grey (`~0.81` sRGB) with very subtle paper fiber grain; tintable by plugin. |
| `mat_plaster` | `1024` | `2.0 m` | `512 px/m` | `0.0` | `ip_cyc` only. Neutral light grey (`~0.82` sRGB) troweled studio plaster with subtle gypsum relief; independently tintable. |
| `mat_concrete` | `1024` | `2.0 m` | `427–445 px/m` | `0.0` | `ip_room_floor` seamless poured polished concrete (trowel clouds & subtle micro-pores; exact 2×2 tile repeat per floor panel for zero seam across the 2×2 room grid). |
| `mat_room_wall` | `1024` | `2.0 m` | `512 px/m` | `0.0` | Matte architectural dark-mid studio grey walls and ceiling slab with roller-paint stipple normal detail. |
| `mat_metal_black` | `512` | `0.5 m` | `1024 px/m` | `0.0` | Matte powder-coated black metal (`rough ~0.55`, subtle enamel stipple) for stands, boom, crossbar, lamp housings, ceiling pipe grid, tripod legs. |
| `mat_metal_chrome` | `512` | `0.5 m` | `1024 px/m` | `1.0` | Brushed stainless/chrome (`rough 0.16–0.26`) for C-stand risers, baby pins, footrest ring, quick-release plate, door lever. |
| `mat_fabric_black` | `512` | `0.5 m` | `1024 px/m` | `0.0` | Woven ripstop matte black nylon (fine weave + reinforced ripstop cross-threads) for softbox/octabox/stripbox shells, flag, sandbags, reflector rim, stool cushion. |
| `mat_diffuser` | `512` | `0.5 m` | `1024 px/m` | `0.0` | **Base colour only** (`mat_diffuser_color.png`, seamless woven translucent-white cloth; no normal/rough/metal/emission maps). Dedicated exclusively to the emitting face of all 5 lights with proportional (unstretched) world UVs; plugin switches on/off & colour temp via material constants. |
| `mat_foam` | `1024` | `1.2 m U / 2.0 m V` | `401–512 px/m` | `0.0` | 2-zone V-seamless atlas for `ip_vflat`: `u < 0.5` matte white foamcore, `u >= 0.5` matte black foamcore with subtle matte paper-faced dimple relief. |
| `mat_wood` | `512` | `0.8 m` | `640 px/m` | `0.0` | Seamless Baltic birch plywood grain (periodic growth rings + elongated grain pores) for apple boxes, posing cube, bench top, studio door, roll cores. |
| `mat_rubber_black` | `512` | `0.5 m` | `1024 px/m` | `0.0` | Matte pebble rubber for floor cables, stand feet, knurled stand knobs, leg lock clamps, pan handle grip, eyecup. |
| `mat_camera` | `1024` | Atlas `[0, 1]` | `~583+ px/m` | `0.0 / 1.0` | Dedicated hero atlas for `ip_camera_tripod` (dielectric powder-coat magnesium body, Voronoi pebble grip, ribbed rubber rings, radial coated lens glass, rear LCD, crimson stripe; `metal = 1.0` on chrome bayonet & knurled dials). |
| `mat_accents` | `512` | Atlas `[0, 1]` | Atlas | `0.0 / 1.0` | 3×2 atlas: yellow cloth gaffer tape (`ip_gaffer_mark`, sandbag tag), crinkled metallic silver & gold reflector faces (`metal = 1.0`), and 3 spare matte paper roll colours (chroma green, slate blue, terracotta) on `ip_backdrop_rack`. |

---

## Light-Anchor Convention

Each of the 5 light pieces (`ip_softbox_rect`, `ip_softbox_octa`, `ip_stripbox`, `ip_beauty_dish`, `ip_fresnel`) defines a **local-space light anchor** recorded in `layouts.json` under `piece_light_anchors[piece]`:
- `position`: `[lx, ly, lz]` — exact centre of the emitting diffuser/lens face in piece-local space (metres).
- `direction`: `[dx, dy, dz]` — unit outward emitting vector in piece-local space (at `yaw = 0`, aims toward `-Y` pitched downward so typical studio placement hits chest height `z ≈ 1.30 m`).
- `emitter_shape` (`"rect"`, `"octa"`, `"disc"`), `emitter_size_m` (`[w, h]`), `beam_angle_deg`.

### Recomputing World-Space Light Anchor After User Movement
Given piece transform `(position = [px, py, pz], yaw_degrees, scale = s)` with `rad = radians(yaw_degrees)`, `c = cos(rad)`, `sn = sin(rad)`:
```text
world_position  = [px + s*(c*lx - sn*ly),  py + s*(sn*lx + c*ly),  pz + s*lz]
world_direction = [c*dx - sn*dy,           sn*dx + c*dy,           dz]
```
Every light entry inside `layouts.json` presets includes both `local_*` and precomputed `world_*` vectors alongside suggested `color_temp_k` and `relative_intensity`.

---

## Layout File Format (`layouts.json`)

Top-level keys:
- `version`: schema version (`1`).
- `convention`: axis, origin, yaw sign, diffuser on/off method, and tintable material names.
- `piece_light_anchors`: local-space light anchors for all 5 light pieces.
- `presets`: map of preset name -> `{ "description": ..., "items": [ ... ] }`.

Each entry in `items`:
```json
{
  "piece": "ip_softbox_octa",
  "position": [-2.35, -2.2, 0.0],
  "yaw_degrees": 133.1,
  "scale": 1.0,
  "variant": "lit",
  "light_anchor": {
    "local_position": [0.0, -1.5842, 2.1752],
    "local_direction": [0.0, -0.91355, -0.40674],
    "world_position": [-1.1933, -1.1175, 2.1752],
    "world_direction": [0.66664, 0.62411, -0.40674],
    "color_temp_k": 5600,
    "relative_intensity": 1.0,
    "emitter_shape": "octa",
    "emitter_size_m": [1.18, 1.18],
    "beam_angle_deg": 105.0
  }
}
```
`light_anchor` is present on light pieces only. `variant` carries semantic hints for the plugin (`"white"`, `"mid_grey"`, `"black"` for backdrop paper/plaster tinting; `"lit"`/`"unlit"` for lights; `"white_toward_subject"` for V-flat bounce orientation; `"silver"` for reflector; `"default"` otherwise). Optional `note` fields clarify placement intent (e.g., V-flat bounce side and Low-key flag beam cut).

### Included Presets
1. **Backdrop and three-point lights**: 6 m mid-grey paper sweep, boom octabox key front-left (`5600 K`, `1.0`), rect softbox fill front-right (`5600 K`, `0.45`), stripbox rim behind-right (`6000 K`, `0.75`), white V-flat bounce angled toward the subject (`white_toward_subject`), full apple box, gaffer mark, sandbags draped on stand spreaders & floor cables routed clear of bags.
2. **Full studio**: Complete `9.6 × 9.2 × 4.0 m` open-front concrete studio (assembled from the 5 split room pieces, 14 instances total), 6 m white paper sweep, 3-point lighting rig, camera on tripod (`y = -3.55 m` facing `+Y`), white V-flat bounce, spare backdrop rack positioned clear of the left wall, posing bench, stool, apple boxes, spare stand, sandbags & cables.
3. **Cyclorama**: 8 m white U-cove cyclorama, gridded beauty dish key (`5500 K`, `1.0`), dual symmetric stripbox rims (`6200 K`, `0.70` each), silver clamshell fill reflector, posing cube, gaffer mark, sandbags & cables routed forward on the flat cyc floor clear of the curved side walls.
4. **Low-key**: Black-tinted 6 m paper sweep, single warm tungsten Fresnel key (`3400 K`, `1.0`), C-stand black flag positioned perpendicular to the Fresnel beam edge (`+6.6°..+17.5°` off-axis) to keep spill off the backdrop while keeping the center beam unobstructed, silver edge-fill reflector, posing stool, gaffer mark, sandbags on the lowest C-stand legs & cable.

---

## Key Design Decisions

- **Paper sweep support**: Free-standing dual heavy background stands + telescoping crossbar (instead of wall/ceiling cables) so `ip_sweep_paper` works cleanly both standalone and inside the studio room.
- **Cyclorama corners**: Two-sided curved U-cove (`R_horiz = 1.15 m`, `R_vert = 0.85 m`, leaving a clean `0.30 m` inner floor corner radius with zero pinching or self-intersection) so GPose cameras can orbit cleanly in either direction.
- **Diffuser on/off**: Single dedicated material `mat_diffuser` with only `mat_diffuser_color.png` baked; the plugin drives on/off glow and colour temperature through the game material's per-material emissive constant.
- **Split room shell**: Broken into 5 modular pieces (`ip_room_floor`, `ip_room_wall_back`, `ip_room_wall_left`, `ip_room_wall_right`, `ip_room_ceiling_rig`) so every vertex stays within `<= 4.0 m` per axis of its own origin for half-float precision.
- **Thin floor sheets & gaffer mark**: `ip_sweep_paper` and `ip_cyc` floor sheets are `1.2 mm` thick (`z = 0.0012 m`) so standing props show no visible sink; `ip_gaffer_mark` spans `z = 0.000..0.0032 m` (`2 mm` proud above the sheet) to prevent z-fighting.
- **Stand spreaders & sandbags**: Light stands use a low flat-base horizontal spreader bar at `z = 0.042 m` matching the lowest C-stand leg (`z = 0.042 m`), so `ip_sandbag` (arched saddle underside `z = 0.055 m`, grounded at `z = 0`) drapes cleanly over both stand types with zero floating and zero triangle intersection.
