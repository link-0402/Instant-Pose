#!/usr/bin/env python3
"""
Instant Pose — Original Modular Photo-Studio Prop Set Generator (Blender 5.2+)

Run headless:
    blender --background --factory-startup --python build_studio.py -- --out <folder>

Builds 27 modular `ip_*` photo-studio pieces from an empty scene (one collection per piece),
packs non-overlapping UVs strictly in [0, 1] per material, sets custom split normals,
bakes procedural PBR textures (`<mat>_color.png`, `<mat>_normal.png`, `<mat>_rough.png`,
`<mat>_metal.png`; `mat_diffuser` bakes base colour only) via Cycles into `<out>/textures/`,
writes `<out>/studio_set.blend` and `<out>/layouts.json`, and prints a single final
`STUDIO_REPORT <json>` summary line.

Conventions:
  - Units: metres (1 BU = 1 m = 1 game unit).
  - Axes: Z up, floor at Z = 0. Subject stands at (0, 0, 0) facing -Y.
  - Piece origins: centre of floor footprint at Z = 0, identity transform.
  - Piece canonical front (yaw_degrees = 0): facing -Y.
"""

import argparse
import json
import math
import os
import sys

import bmesh
import bpy
from mathutils import Matrix, Vector


# =============================================================================
# Constants & Material / Atlas Definitions
# =============================================================================

SEED = 42

# Atlas sub-rectangles (u0, v0, u1, v1) inside [0, 1]^2.
FULL_UV = (0.0, 0.0, 1.0, 1.0)

FOAM_WHITE = (0.0, 0.0, 0.49, 1.0)
FOAM_BLACK = (0.51, 0.0, 1.0, 1.0)

# mat_camera (1024x1024) hero atlas tiles
CAM_BODY = (0.0, 0.50, 0.50, 1.0)       # Matte black magnesium alloy
CAM_GRIP = (0.50, 0.72, 1.0, 1.0)       # Pebble leatherette grip
CAM_RIB = (0.50, 0.50, 1.0, 0.72)       # Ribbed rubber lens focus/zoom rings
CAM_GLASS = (0.0, 0.0, 0.50, 0.50)      # Deep coated radial lens glass
CAM_LCD = (0.50, 0.25, 0.75, 0.50)      # Rear LCD screen
CAM_RED = (0.75, 0.25, 1.0, 0.50)       # Red pro-lens accent ring
CAM_METAL = (0.50, 0.0, 0.75, 0.25)     # Brushed silver bayonet / mount
CAM_DIAL = (0.75, 0.0, 1.0, 0.25)       # Knurled dark gunmetal dials / hot-shoe

# mat_accents (512x512) 3x2 tile atlas
ACC_TAPE_YELLOW = (0.0, 0.50, 1.0 / 3.0, 1.0)
ACC_REFL_SILVER = (1.0 / 3.0, 0.50, 2.0 / 3.0, 1.0)
ACC_REFL_GOLD = (2.0 / 3.0, 0.50, 1.0, 1.0)
ACC_ROLL_GREEN = (0.0, 0.0, 1.0 / 3.0, 0.50)
ACC_ROLL_BLUE = (1.0 / 3.0, 0.0, 2.0 / 3.0, 0.50)
ACC_ROLL_TERRA = (2.0 / 3.0, 0.0, 1.0, 0.50)

# Material baking resolutions: (color_res, aux_res)
# aux_res is used for Normal, Roughness, and Metallic (mat_diffuser bakes color only).
MATERIAL_SPECS = {
    "mat_paper": (512, 512),
    "mat_plaster": (1024, 1024),
    "mat_concrete": (1024, 1024),
    "mat_room_wall": (1024, 1024),
    "mat_metal_black": (512, 512),
    "mat_metal_chrome": (512, 512),
    "mat_fabric_black": (512, 512),
    "mat_diffuser": (512, 512),
    "mat_foam": (1024, 1024),
    "mat_wood": (512, 512),
    "mat_rubber_black": (512, 512),
    "mat_camera": (1024, 1024),
    "mat_accents": (512, 512),
}

# Seamless tiling real-world tile sizes (metres per [0, 1] UV repeat).
# Every material here bakes a seamless periodic texture and uses world-scaled UVs
# (u, v in metres / tile_size, allowed > 1) for >= 400 px/m effective texel density.
TILE_SIZES_M = {
    "mat_concrete": 2.0,      # 1024 / 2.0 = 512 px/m
    "mat_room_wall": 2.0,     # 1024 / 2.0 = 512 px/m
    "mat_paper": 1.0,         #  512 / 1.0 = 512 px/m
    "mat_plaster": 2.0,       # 1024 / 2.0 = 512 px/m
    "mat_wood": 0.8,          #  512 / 0.8 = 640 px/m
    "mat_fabric_black": 0.5,  #  512 / 0.5 = 1024 px/m
    "mat_metal_black": 0.5,   #  512 / 0.5 = 1024 px/m
    "mat_metal_chrome": 0.5,  #  512 / 0.5 = 1024 px/m
    "mat_rubber_black": 0.5,  #  512 / 0.5 = 1024 px/m
    "mat_diffuser": 0.5,      #  512 / 0.5 = 1024 px/m
}

# mat_foam is a 2-zone V-tiling atlas: left u in [0, 0.49] white, right u in [0.51, 1.0] black;
# V wraps seamlessly with 1.0 tile = 2.0 m (1024 / 2.0 = 512 px/m vertical; ~409 px/m horizontal).
FOAM_TILE_V_M = 2.0


# =============================================================================
# Math & Transform Helpers
# =============================================================================

def frame_from_axis(direction):
    """Return orthonormal right-handed basis (right, up, fwd) with fwd = normalized direction."""
    fwd = Vector(direction).normalized()
    ref = Vector((0.0, 0.0, 1.0)) if abs(fwd.z) < 0.98 else Vector((1.0, 0.0, 0.0))
    right = fwd.cross(ref).normalized()
    up = right.cross(fwd).normalized()
    return right, up, fwd


def matrix_from_pos_fwd(pos, fwd, up_hint=(0.0, 0.0, 1.0)):
    """Build 4x4 transform whose local +Z is fwd, +X is right, +Y is up."""
    z_ax = Vector(fwd).normalized()
    uh = Vector(up_hint).normalized()
    if abs(z_ax.dot(uh)) > 0.99:
        uh = Vector((0.0, 1.0, 0.0))
    x_ax = uh.cross(z_ax).normalized()
    y_ax = z_ax.cross(x_ax).normalized()
    m = Matrix((
        (x_ax.x, y_ax.x, z_ax.x, pos[0]),
        (x_ax.y, y_ax.y, z_ax.y, pos[1]),
        (x_ax.z, y_ax.z, z_ax.z, pos[2]),
        (0.0, 0.0, 0.0, 1.0),
    ))
    return m


def head_matrix(origin, pitch_deg):
    """
    Build a 4x4 transform for a light head at `origin` aiming toward -Y
    pitched downward by `pitch_deg` degrees:
      local +X -> world +X (right when viewed from behind? Wait: +X is image-right in Front view)
      local +Z -> emitting direction = (0, -cos(p), -sin(p))
      local +Y -> head-up = (0, -sin(p), cos(p))  (wait: check right-handedness!)
    Check determinant:
      X = (1, 0, 0)
      Y = (0, -sin(p), cos(p))
      Z = (0, -cos(p), -sin(p))
      X x Y = (0, -cos(p), -sin(p)) = Z. Det = +1 (proper right-handed rotation!).
    At pitch = 0: X=(1,0,0), Y=(0,0,1) [up], Z=(0,-1,0) [forward -Y].
    At pitch > 0: Z tilts downward (-Z) while Y tilts forward (-Y).
    """
    p = math.radians(pitch_deg)
    cp, sp = math.cos(p), math.sin(p)
    return Matrix((
        (1.0, 0.0, 0.0, origin[0]),
        (0.0, -sp, -cp, origin[1]),
        (0.0, cp, -sp, origin[2]),
        (0.0, 0.0, 0.0, 1.0),
    ))


def yaw_to_target(px, py, tx=0.0, ty=0.0):
    """
    Return yaw_degrees so a piece whose canonical front is -Y aims horizontally
    from (px, py) directly toward (tx, ty).
    Under R_z(yaw), (0, -1) -> (sin(yaw), -cos(yaw)).
    """
    return math.degrees(math.atan2(tx - px, -(ty - py)))


def transform_anchor(local_anchor, position, yaw_degrees, scale=1.0):
    """Transform a local light anchor into world space given piece placement."""
    rad = math.radians(yaw_degrees)
    c, s = math.cos(rad), math.sin(rad)
    lx, ly, lz = local_anchor["position"]
    dx, dy, dz = local_anchor["direction"]
    wx = position[0] + scale * (c * lx - s * ly)
    wy = position[1] + scale * (s * lx + c * ly)
    wz = position[2] + scale * lz
    wdx = c * dx - s * dy
    wdy = s * dx + c * dy
    wdz = dz
    dlen = math.sqrt(wdx * wdx + wdy * wdy + wdz * wdz) or 1.0
    return {
        "world_position": [round(wx, 4), round(wy, 4), round(wz, 4)],
        "world_direction": [round(wdx / dlen, 5), round(wdy / dlen, 5), round(wdz / dlen, 5)],
    }


# =============================================================================
# MeshBuilder — Pure BMesh Geometry, Exact Outward Normals, Shelf UV Packer
# =============================================================================

class MeshBuilder:
    """
    Constructs clean quad/tri geometry with explicit outward winding, per-part
    smoothness and hard-edge control, and automatic non-overlapping [0, 1] UV
    packing per material / atlas region.
    """

    def __init__(self, name):
        self.name = name
        self.bm = bmesh.new()
        self.uv_layer = self.bm.loops.layers.uv.verify()
        self.mat_to_idx = {}
        self.mat_list = []
        # Each island: (mat_name, atlas_rect, fit_full, [BMFace, ...])
        self.islands = []
        self.force_sharp_edges = set()

    def _mat_idx(self, mat_name):
        if mat_name not in self.mat_to_idx:
            self.mat_to_idx[mat_name] = len(self.mat_list)
            self.mat_list.append(mat_name)
        return self.mat_to_idx[mat_name]

    def _make_face(self, verts, uvs, mat_idx, smooth):
        """Create one face with assigned UVs; returns BMFace or None if degenerate."""
        # Reject duplicate vertices
        if len(verts) < 3 or len(set(verts)) != len(verts):
            return None
        try:
            f = self.bm.faces.new(verts)
        except ValueError:
            return None
        f.material_index = mat_idx
        f.smooth = smooth
        for loop, uv in zip(f.loops, uvs):
            loop[self.uv_layer].uv = (float(uv[0]), float(uv[1]))
        return f

    def _ensure_closed_outward(self, faces):
        """Check signed volume of a closed face shell; flip if inverted."""
        if not faces:
            return
        vol6 = 0.0
        for f in faces:
            vs = [v.co for v in f.verts]
            v0 = vs[0]
            for i in range(1, len(vs) - 1):
                vol6 += v0.dot(vs[i].cross(vs[i + 1]))
        if vol6 < 0.0:
            for f in faces:
                f.normal_flip()

    def _register_island(self, mat_name, atlas_rect, faces, fit_full=False):
        valid = [f for f in faces if f is not None and f.is_valid]
        if valid:
            self.islands.append((mat_name, atlas_rect, fit_full, valid))

    # ------------------------------------------------------------------
    # Primitives
    # ------------------------------------------------------------------

    def add_box(self, size, matrix=None, mat="mat_metal_black", atlas=FULL_UV,
                center=(0.0, 0.0, 0.0), face_mats=None, face_atlases=None,
                fit_full_faces=None):
        """
        Add an axis-aligned box of dimensions (sx, sy, sz) centered at `center`,
        then transformed by `matrix`. Each of the 6 faces is its own flat UV island.
        Face order: 0=-X, 1=+X, 2=-Y, 3=+Y, 4=-Z, 5=+Z.
        """
        sx, sy, sz = size
        hx, hy, hz = sx * 0.5, sy * 0.5, sz * 0.5
        cx, cy, cz = center
        m = matrix if matrix is not None else Matrix.Identity(4)

        corners = [
            Vector((cx - hx, cy - hy, cz - hz)),  # 0
            Vector((cx + hx, cy - hy, cz - hz)),  # 1
            Vector((cx + hx, cy + hy, cz - hz)),  # 2
            Vector((cx - hx, cy + hy, cz - hz)),  # 3
            Vector((cx - hx, cy - hy, cz + hz)),  # 4
            Vector((cx + hx, cy - hy, cz + hz)),  # 5
            Vector((cx + hx, cy + hy, cz + hz)),  # 6
            Vector((cx - hx, cy + hy, cz + hz)),  # 7
        ]
        bmv = [self.bm.verts.new(m @ c) for c in corners]

        # Outward CCW quads with upright, positive-area physical-metre UVs (never mirrored)
        specs = [
            ((3, 0, 4, 7), ((0, 0), (sy, 0), (sy, sz), (0, sz))),  # -X
            ((1, 2, 6, 5), ((0, 0), (sy, 0), (sy, sz), (0, sz))),  # +X
            ((0, 1, 5, 4), ((0, 0), (sx, 0), (sx, sz), (0, sz))),  # -Y
            ((2, 3, 7, 6), ((0, 0), (sx, 0), (sx, sz), (0, sz))),  # +Y
            ((3, 2, 1, 0), ((0, 0), (sx, 0), (sx, sy), (0, sy))),  # -Z
            ((4, 5, 6, 7), ((0, 0), (sx, 0), (sx, sy), (0, sy))),  # +Z
        ]
        all_faces = []
        for idx, (vi, uvs) in enumerate(specs):
            fm = face_mats[idx] if (face_mats and idx in face_mats) else mat
            fa = face_atlases[idx] if (face_atlases and idx in face_atlases) else atlas
            ff = bool(fit_full_faces and idx in fit_full_faces)
            f = self._make_face([bmv[i] for i in vi], uvs, self._mat_idx(fm), smooth=False)
            if f:
                all_faces.append(f)
                self._register_island(fm, fa, [f], fit_full=ff)
        self._ensure_closed_outward(all_faces)

    def add_beveled_box(self, size, bevel=0.008, matrix=None, mat="mat_wood",
                        atlas=FULL_UV, center=(0.0, 0.0, 0.0)):
        """
        Add a crisp single-step chamfered/beveled box (all quads + 8 corner tris,
        no n-gons, flat shaded with clean light-catching chamfers).
        """
        sx, sy, sz = size
        b = min(bevel, sx * 0.25, sy * 0.25, sz * 0.25)
        hx, hy, hz = sx * 0.5, sy * 0.5, sz * 0.5
        cx, cy, cz = center
        m = matrix if matrix is not None else Matrix.Identity(4)

        # Build by creating 6 inset face quads and bridging edges + corner tris.
        # 24 vertices: 4 per face, ordered CCW looking from outside.
        def xf(x, y, z):
            return self.bm.verts.new(m @ Vector((cx + x, cy + y, cz + z)))

        ix, iy, iz = hx - b, hy - b, hz - b
        # For each of the 6 faces, 4 inset corners in CCW outward order:
        f_top = [xf(-ix, -iy, hz), xf(ix, -iy, hz), xf(ix, iy, hz), xf(-ix, iy, hz)]       # +Z
        f_bot = [xf(-ix, iy, -hz), xf(ix, iy, -hz), xf(ix, -iy, -hz), xf(-ix, -iy, -hz)]   # -Z
        f_fro = [xf(-ix, -hy, -iz), xf(ix, -hy, -iz), xf(ix, -hy, iz), xf(-ix, -hy, iz)]   # -Y
        f_bak = [xf(ix, hy, -iz), xf(-ix, hy, -iz), xf(-ix, hy, iz), xf(ix, hy, iz)]       # +Y
        f_lft = [xf(-hx, iy, -iz), xf(-hx, -iy, -iz), xf(-hx, -iy, iz), xf(-hx, iy, iz)]   # -X
        f_rgt = [xf(hx, -iy, -iz), xf(hx, iy, -iz), xf(hx, iy, iz), xf(hx, -iy, iz)]       # +X

        midx = self._mat_idx(mat)
        all_faces = []

        def add_quad_island(vs, w, h):
            f = self._make_face(vs, ((0, 0), (w, 0), (w, h), (0, h)), midx, smooth=False)
            if f:
                all_faces.append(f)
                self._register_island(mat, atlas, [f])

        def add_tri_island(vs, s):
            f = self._make_face(vs, ((0, 0), (s, 0), (s * 0.5, s * 0.86)), midx, smooth=False)
            if f:
                all_faces.append(f)
                self._register_island(mat, atlas, [f])

        # 6 main faces
        add_quad_island(f_top, 2 * ix, 2 * iy)
        add_quad_island(f_bot, 2 * ix, 2 * iy)
        add_quad_island(f_fro, 2 * ix, 2 * iz)
        add_quad_island(f_bak, 2 * ix, 2 * iz)
        add_quad_island(f_lft, 2 * iy, 2 * iz)
        add_quad_island(f_rgt, 2 * iy, 2 * iz)

        bw = b * 1.414
        # 12 edge chamfers (CCW outward)
        # Top 4 edges
        add_quad_island([f_fro[3], f_fro[2], f_top[1], f_top[0]], 2 * ix, bw)
        add_quad_island([f_rgt[3], f_rgt[2], f_top[2], f_top[1]], 2 * iy, bw)
        add_quad_island([f_bak[3], f_bak[2], f_top[3], f_top[2]], 2 * ix, bw)
        add_quad_island([f_lft[3], f_lft[2], f_top[0], f_top[3]], 2 * iy, bw)
        # Bottom 4 edges
        add_quad_island([f_bot[3], f_bot[2], f_fro[1], f_fro[0]], 2 * ix, bw)
        add_quad_island([f_bot[2], f_bot[1], f_rgt[1], f_rgt[0]], 2 * iy, bw)
        add_quad_island([f_bot[1], f_bot[0], f_bak[1], f_bak[0]], 2 * ix, bw)
        add_quad_island([f_bot[0], f_bot[3], f_lft[1], f_lft[0]], 2 * iy, bw)
        # 4 vertical edges
        add_quad_island([f_lft[1], f_fro[0], f_fro[3], f_lft[2]], bw, 2 * iz)
        add_quad_island([f_fro[1], f_rgt[0], f_rgt[3], f_fro[2]], bw, 2 * iz)
        add_quad_island([f_rgt[1], f_bak[0], f_bak[3], f_rgt[2]], bw, 2 * iz)
        add_quad_island([f_bak[1], f_lft[0], f_lft[3], f_bak[2]], bw, 2 * iz)

        # 8 corner chamfer triangles (CCW outward)
        add_tri_island([f_top[0], f_lft[2], f_fro[3]], bw)
        add_tri_island([f_top[1], f_fro[2], f_rgt[3]], bw)
        add_tri_island([f_top[2], f_rgt[2], f_bak[3]], bw)
        add_tri_island([f_top[3], f_bak[2], f_lft[3]], bw)
        add_tri_island([f_bot[3], f_fro[0], f_lft[1]], bw)
        add_tri_island([f_bot[2], f_rgt[0], f_fro[1]], bw)
        add_tri_island([f_bot[1], f_bak[0], f_rgt[1]], bw)
        add_tri_island([f_bot[0], f_lft[0], f_bak[1]], bw)

        self._ensure_closed_outward(all_faces)

    def add_frustum(self, r0, r1, length, segments=16, matrix=None,
                    mat="mat_metal_black", atlas=FULL_UV,
                    cap0=True, cap1=True, z0=0.0, smooth_side=True,
                    cap0_mat=None, cap1_mat=None, cap0_atlas=None, cap1_atlas=None,
                    cap1_fit_full=False):
        """
        Add a cylinder / frustum along local +Z from z0 to z0 + length.
        Zero n-gons: caps use center-fan triangles.
        """
        m = matrix if matrix is not None else Matrix.Identity(4)
        z1 = z0 + length
        ring0 = []
        ring1 = []
        for i in range(segments):
            ang = 2.0 * math.pi * i / segments
            ca, sa = math.cos(ang), math.sin(ang)
            ring0.append(self.bm.verts.new(m @ Vector((r0 * ca, r0 * sa, z0))))
            ring1.append(self.bm.verts.new(m @ Vector((r1 * ca, r1 * sa, z1))))

        midx = self._mat_idx(mat)
        circum = 2.0 * math.pi * max((r0 + r1) * 0.5, 1e-4)
        side_faces = []
        for i in range(segments):
            ni = (i + 1) % segments
            u0 = circum * i / segments
            u1 = circum * (i + 1) / segments
            f = self._make_face(
                [ring0[i], ring0[ni], ring1[ni], ring1[i]],
                ((u0, 0.0), (u1, 0.0), (u1, length), (u0, length)),
                midx,
                smooth=smooth_side,
            )
            if f:
                side_faces.append(f)
        self._register_island(mat, atlas, side_faces)

        all_faces = list(side_faces)
        if cap0 and r0 > 1e-6:
            cm = cap0_mat or mat
            ca_rect = cap0_atlas or atlas
            cmidx = self._mat_idx(cm)
            c0 = self.bm.verts.new(m @ Vector((0.0, 0.0, z0)))
            cfaces = []
            for i in range(segments):
                ni = (i + 1) % segments
                a0 = 2.0 * math.pi * i / segments
                a1 = 2.0 * math.pi * ni / segments
                f = self._make_face(
                    [c0, ring0[ni], ring0[i]],
                    ((r0, r0),
                     (r0 + r0 * math.cos(a1), r0 + r0 * math.sin(a1)),
                     (r0 + r0 * math.cos(a0), r0 + r0 * math.sin(a0))),
                    cmidx,
                    smooth=False,
                )
                if f:
                    cfaces.append(f)
            self._register_island(cm, ca_rect, cfaces)
            all_faces.extend(cfaces)

        if cap1 and r1 > 1e-6:
            cm = cap1_mat or mat
            ca_rect = cap1_atlas or atlas
            cmidx = self._mat_idx(cm)
            c1 = self.bm.verts.new(m @ Vector((0.0, 0.0, z1)))
            cfaces = []
            for i in range(segments):
                ni = (i + 1) % segments
                a0 = 2.0 * math.pi * i / segments
                a1 = 2.0 * math.pi * ni / segments
                f = self._make_face(
                    [c1, ring1[i], ring1[ni]],
                    ((r1, r1),
                     (r1 + r1 * math.cos(a0), r1 + r1 * math.sin(a0)),
                     (r1 + r1 * math.cos(a1), r1 + r1 * math.sin(a1))),
                    cmidx,
                    smooth=False,
                )
                if f:
                    cfaces.append(f)
            self._register_island(cm, ca_rect, cfaces, fit_full=cap1_fit_full)
            all_faces.extend(cfaces)

        if cap0 and cap1:
            self._ensure_closed_outward(all_faces)

    def add_cylinder(self, radius, length, segments=16, matrix=None,
                     mat="mat_metal_black", atlas=FULL_UV,
                     cap0=True, cap1=True, z0=0.0, smooth_side=True, **kwargs):
        self.add_frustum(radius, radius, length, segments=segments, matrix=matrix,
                         mat=mat, atlas=atlas, cap0=cap0, cap1=cap1, z0=z0,
                         smooth_side=smooth_side, **kwargs)

    def add_strut(self, p0, p1, r0, r1=None, segments=12, mat="mat_metal_black",
                  atlas=FULL_UV, cap0=True, cap1=True):
        """Add a cylinder/frustum connecting 3D points p0 -> p1."""
        v0 = Vector(p0)
        v1 = Vector(p1)
        d = v1 - v0
        length = d.length
        if length < 1e-6:
            return
        m = matrix_from_pos_fwd(v0, d)
        self.add_frustum(r0, r0 if r1 is None else r1, length, segments=segments,
                         matrix=m, mat=mat, atlas=atlas, cap0=cap0, cap1=cap1)

    def add_lathe(self, profile_rz, segments=20, matrix=None,
                  mat="mat_metal_black", atlas=FULL_UV,
                  cap_bottom=False, cap_top=False, smooth=True,
                  flip_normals=False):
        """
        Revolve a list of (r, z) points around local Z axis.
        profile_rz should run bottom-to-top with positive radii.
        """
        m = matrix if matrix is not None else Matrix.Identity(4)
        rings = []
        v_coords = [0.0]
        for k in range(1, len(profile_rz)):
            dr = profile_rz[k][0] - profile_rz[k - 1][0]
            dz = profile_rz[k][1] - profile_rz[k - 1][1]
            v_coords.append(v_coords[-1] + math.hypot(dr, dz))

        avg_r = sum(p[0] for p in profile_rz) / max(1, len(profile_rz))
        circum = 2.0 * math.pi * max(avg_r, 1e-4)

        for r, z in profile_rz:
            ring = []
            for i in range(segments):
                ang = 2.0 * math.pi * i / segments
                ring.append(self.bm.verts.new(m @ Vector((r * math.cos(ang), r * math.sin(ang), z))))
            rings.append(ring)

        midx = self._mat_idx(mat)
        side_faces = []
        for k in range(len(rings) - 1):
            v0_uv, v1_uv = v_coords[k], v_coords[k + 1]
            for i in range(segments):
                ni = (i + 1) % segments
                u0 = circum * i / segments
                u1 = circum * (i + 1) / segments
                if not flip_normals:
                    verts = [rings[k][i], rings[k][ni], rings[k + 1][ni], rings[k + 1][i]]
                    uvs = ((u0, v0_uv), (u1, v0_uv), (u1, v1_uv), (u0, v1_uv))
                else:
                    verts = [rings[k][ni], rings[k][i], rings[k + 1][i], rings[k + 1][ni]]
                    uvs = ((u0, v0_uv), (u1, v0_uv), (u1, v1_uv), (u0, v1_uv))
                f = self._make_face(verts, uvs, midx, smooth=smooth)
                if f:
                    side_faces.append(f)
        self._register_island(mat, atlas, side_faces)

        all_faces = list(side_faces)
        if cap_bottom and profile_rz[0][0] > 1e-6:
            r0, z0 = profile_rz[0]
            c0 = self.bm.verts.new(m @ Vector((0.0, 0.0, z0)))
            cfaces = []
            for i in range(segments):
                ni = (i + 1) % segments
                a0 = 2.0 * math.pi * i / segments
                a1 = 2.0 * math.pi * ni / segments
                vs = [c0, rings[0][ni], rings[0][i]] if not flip_normals else [c0, rings[0][i], rings[0][ni]]
                f = self._make_face(
                    vs,
                    ((r0, r0), (r0 + r0 * math.cos(a1), r0 + r0 * math.sin(a1)),
                     (r0 + r0 * math.cos(a0), r0 + r0 * math.sin(a0))),
                    midx, smooth=False,
                )
                if f:
                    cfaces.append(f)
            self._register_island(mat, atlas, cfaces)
            all_faces.extend(cfaces)

        if cap_top and profile_rz[-1][0] > 1e-6:
            r1, z1 = profile_rz[-1]
            c1 = self.bm.verts.new(m @ Vector((0.0, 0.0, z1)))
            cfaces = []
            for i in range(segments):
                ni = (i + 1) % segments
                a0 = 2.0 * math.pi * i / segments
                a1 = 2.0 * math.pi * ni / segments
                vs = [c1, rings[-1][i], rings[-1][ni]] if not flip_normals else [c1, rings[-1][ni], rings[-1][i]]
                f = self._make_face(
                    vs,
                    ((r1, r1), (r1 + r1 * math.cos(a0), r1 + r1 * math.sin(a0)),
                     (r1 + r1 * math.cos(a1), r1 + r1 * math.sin(a1))),
                    midx, smooth=False,
                )
                if f:
                    cfaces.append(f)
            self._register_island(mat, atlas, cfaces)
            all_faces.extend(cfaces)

        if cap_bottom and cap_top and not flip_normals:
            self._ensure_closed_outward(all_faces)

    def add_tube(self, points, radius, segments=10, mat="mat_rubber_black",
                 atlas=FULL_UV, cap_ends=True, closed_loop=False):
        """Sweep a circular cross-section along a 3D polyline using twist-free parallel transport."""
        pts = [Vector(p) for p in points]
        n = len(pts)
        if n < 2:
            return

        # Compute smooth tangents
        tangents = []
        for i in range(n):
            if closed_loop:
                t = pts[(i + 1) % n] - pts[(i - 1) % n]
            elif i == 0:
                t = pts[1] - pts[0]
            elif i == n - 1:
                t = pts[-1] - pts[-2]
            else:
                t = pts[i + 1] - pts[i - 1]
            if t.length < 1e-8:
                t = Vector((0.0, 0.0, 1.0))
            tangents.append(t.normalized())

        # Parallel transport frames (Bishop frame)
        r0, u0, _ = frame_from_axis(tangents[0])
        frames = [(r0, u0)]
        for i in range(1, n):
            prev_t = tangents[i - 1]
            cur_t = tangents[i]
            prev_r, prev_u = frames[-1]
            axis = prev_t.cross(cur_t)
            dot = max(-1.0, min(1.0, prev_t.dot(cur_t)))
            if axis.length > 1e-6:
                ang = math.acos(dot)
                rot = Matrix.Rotation(ang, 3, axis.normalized())
                cur_r = (rot @ prev_r).normalized()
            else:
                cur_r = prev_r.copy()
            # Re-orthogonalize
            cur_u = cur_t.cross(cur_r).normalized()
            cur_r = cur_u.cross(cur_t).normalized()
            frames.append((cur_r, cur_u))

        # Arc lengths for UVs
        arc = [0.0]
        for i in range(1, n):
            arc.append(arc[-1] + (pts[i] - pts[i - 1]).length)

        rings = []
        for i in range(n):
            r_ax, u_ax = frames[i]
            ring = []
            for j in range(segments):
                ang = 2.0 * math.pi * j / segments
                co = pts[i] + radius * (math.cos(ang) * r_ax + math.sin(ang) * u_ax)
                ring.append(self.bm.verts.new(co))
            rings.append(ring)

        circum = 2.0 * math.pi * radius
        midx = self._mat_idx(mat)
        side_faces = []
        seg_count = n if closed_loop else n - 1
        for i in range(seg_count):
            ni = (i + 1) % n
            v0 = arc[i]
            v1 = arc[ni] if ni > i else arc[-1] + (pts[0] - pts[-1]).length
            for j in range(segments):
                nj = (j + 1) % segments
                u0 = circum * j / segments
                u1 = circum * (j + 1) / segments
                f = self._make_face(
                    [rings[i][j], rings[i][nj], rings[ni][nj], rings[ni][j]],
                    ((u0, v0), (u1, v0), (u1, v1), (u0, v1)),
                    midx, smooth=True,
                )
                if f:
                    side_faces.append(f)
        self._register_island(mat, atlas, side_faces)

        all_faces = list(side_faces)
        if cap_ends and not closed_loop:
            c0 = self.bm.verts.new(pts[0])
            cfaces0 = []
            for j in range(segments):
                nj = (j + 1) % segments
                a0 = 2.0 * math.pi * j / segments
                a1 = 2.0 * math.pi * nj / segments
                f = self._make_face(
                    [c0, rings[0][nj], rings[0][j]],
                    ((radius, radius),
                     (radius + radius * math.cos(a1), radius + radius * math.sin(a1)),
                     (radius + radius * math.cos(a0), radius + radius * math.sin(a0))),
                    midx, smooth=False,
                )
                if f:
                    cfaces0.append(f)
            self._register_island(mat, atlas, cfaces0)
            all_faces.extend(cfaces0)

            c1 = self.bm.verts.new(pts[-1])
            cfaces1 = []
            for j in range(segments):
                nj = (j + 1) % segments
                a0 = 2.0 * math.pi * j / segments
                a1 = 2.0 * math.pi * nj / segments
                f = self._make_face(
                    [c1, rings[-1][j], rings[-1][nj]],
                    ((radius, radius),
                     (radius + radius * math.cos(a0), radius + radius * math.sin(a0)),
                     (radius + radius * math.cos(a1), radius + radius * math.sin(a1))),
                    midx, smooth=False,
                )
                if f:
                    cfaces1.append(f)
            self._register_island(mat, atlas, cfaces1)
            all_faces.extend(cfaces1)
            self._ensure_closed_outward(all_faces)

    def add_quad(self, p0, p1, p2, p3, mat="mat_diffuser", atlas=FULL_UV,
                 expected_normal=None, smooth=False, fit_full=False):
        """Add a single flat quad with metric UVs and verified normal orientation."""
        vs = [self.bm.verts.new(Vector(p)) for p in (p0, p1, p2, p3)]
        w = (vs[1].co - vs[0].co).length
        h = (vs[3].co - vs[0].co).length
        f = self._make_face(vs, ((0, 0), (w, 0), (w, h), (0, h)), self._mat_idx(mat), smooth=smooth)
        if f:
            if expected_normal is not None:
                f.normal_update()
                if f.normal.dot(Vector(expected_normal)) < 0.0:
                    f.normal_flip()
            self._register_island(mat, atlas, [f], fit_full=fit_full)
        return f

    def add_disc(self, radius, segments=24, matrix=None, mat="mat_diffuser",
                 atlas=FULL_UV, z=0.0, normal_sign=1, fit_full=False):
        """Add a single-sided circular disc in local XY at local z, facing +Z or -Z."""
        m = matrix if matrix is not None else Matrix.Identity(4)
        c = self.bm.verts.new(m @ Vector((0.0, 0.0, z)))
        ring = []
        for i in range(segments):
            ang = 2.0 * math.pi * i / segments
            ring.append(self.bm.verts.new(m @ Vector((radius * math.cos(ang), radius * math.sin(ang), z))))
        midx = self._mat_idx(mat)
        faces = []
        for i in range(segments):
            ni = (i + 1) % segments
            a0 = 2.0 * math.pi * i / segments
            a1 = 2.0 * math.pi * ni / segments
            if normal_sign >= 0:
                vs = [c, ring[i], ring[ni]]
                uvs = ((radius, radius),
                       (radius + radius * math.cos(a0), radius + radius * math.sin(a0)),
                       (radius + radius * math.cos(a1), radius + radius * math.sin(a1)))
            else:
                vs = [c, ring[ni], ring[i]]
                uvs = ((radius, radius),
                       (radius + radius * math.cos(a1), radius + radius * math.sin(a1)),
                       (radius + radius * math.cos(a0), radius + radius * math.sin(a0)))
            f = self._make_face(vs, uvs, midx, smooth=False)
            if f:
                faces.append(f)
        self._register_island(mat, atlas, faces, fit_full=fit_full)

    def add_loft_rings(self, rings_pts, mat="mat_fabric_black", atlas=FULL_UV,
                       smooth=True, closed_u=True, cap_end=False,
                       cap_end_mat=None, cap_end_atlas=None, cap_end_fit_full=False,
                       flip_normals=False):
        """
        Loft a sequence of equal-length 3D rings into clean quads.
        rings_pts: list of M rings, each a list of N 3D points.
        """
        m_cnt = len(rings_pts)
        n_cnt = len(rings_pts[0])
        bm_rings = [[self.bm.verts.new(Vector(p)) for p in ring] for ring in rings_pts]

        # Compute cumulative arc lengths along V (ring index) and per-ring U (avoid taper stretch!)
        v_acc = [0.0]
        for r in range(1, m_cnt):
            avg_step = sum((bm_rings[r][j].co - bm_rings[r - 1][j].co).length
                           for j in range(n_cnt)) / n_cnt
            v_acc.append(v_acc[-1] + avg_step)

        u_acc_rings = []
        for r in range(m_cnt):
            ua = [0.0]
            for j in range(1, n_cnt + (1 if closed_u else 0)):
                ua.append(ua[-1] + (bm_rings[r][j % n_cnt].co - bm_rings[r][j - 1].co).length)
            # Center each ring's U around 0 so tapered panels expand symmetrically without skew
            half_p = 0.5 * ua[-1]
            u_acc_rings.append([u - half_p for u in ua])

        midx = self._mat_idx(mat)
        faces = []
        j_lim = n_cnt if closed_u else n_cnt - 1
        for r in range(m_cnt - 1):
            u_r0 = u_acc_rings[r]
            u_r1 = u_acc_rings[r + 1]
            for j in range(j_lim):
                nj = (j + 1) % n_cnt
                vs = [bm_rings[r][j], bm_rings[r][nj], bm_rings[r + 1][nj], bm_rings[r + 1][j]]
                uvs = ((u_r0[j], v_acc[r]), (u_r0[j + 1], v_acc[r]),
                       (u_r1[j + 1], v_acc[r + 1]), (u_r1[j], v_acc[r + 1]))
                if flip_normals:
                    vs = [vs[0], vs[3], vs[2], vs[1]]
                    uvs = ((u_r0[j], v_acc[r]), (u_r1[j], v_acc[r + 1]),
                           (u_r1[j + 1], v_acc[r + 1]), (u_r0[j + 1], v_acc[r]))
                f = self._make_face(vs, uvs, midx, smooth=smooth)
                if f:
                    faces.append(f)
        self._register_island(mat, atlas, faces)

        if cap_end and closed_u:
            last_ring = bm_rings[-1]
            cm = cap_end_mat or mat
            ca = cap_end_atlas or atlas
            cmidx = self._mat_idx(cm)
            center_co = sum((v.co for v in last_ring), Vector()) / n_cnt
            cv = self.bm.verts.new(center_co)
            # Local 2D projection on the cap plane for distortion-free cap UVs
            e1 = (last_ring[0].co - center_co).normalized()
            norm = (last_ring[0].co - center_co).cross(last_ring[max(1, n_cnt // 4)].co - center_co).normalized()
            e2 = norm.cross(e1).normalized()
            cfaces = []
            for j in range(n_cnt):
                nj = (j + 1) % n_cnt
                p_a = last_ring[j].co - center_co
                p_b = last_ring[nj].co - center_co
                vs = [cv, last_ring[j], last_ring[nj]] if not flip_normals else [cv, last_ring[nj], last_ring[j]]
                uvs = ((0.0, 0.0), (p_a.dot(e1), p_a.dot(e2)), (p_b.dot(e1), p_b.dot(e2)))
                if flip_normals:
                    uvs = (uvs[0], uvs[2], uvs[1])
                f = self._make_face(vs, uvs, cmidx, smooth=False)
                if f:
                    cfaces.append(f)
            self._register_island(cm, ca, cfaces, fit_full=cap_end_fit_full)

    def add_panel_with_oval_cutout(self, width, height, thickness, hole_w, hole_h,
                                   matrix=None, mat="mat_wood", atlas=FULL_UV):
        """
        Add a solid rectangular plywood panel (in local X-Z, extruded along Y in [-t/2, +t/2])
        with a centered 12-segment rounded-oval hand-hold cutout. Pure quads, zero n-gons!
        """
        m = matrix if matrix is not None else Matrix.Identity(4)
        hw, hh = width * 0.5, height * 0.5
        ht = thickness * 0.5
        rx, rz = hole_w * 0.5, hole_h * 0.5

        # 16 paired points around the perimeter and the oval cutout
        n = 16
        outer_2d = []
        inner_2d = []
        for i in range(n):
            ang = 2.0 * math.pi * i / n
            ca, sa = math.cos(ang), math.sin(ang)
            # Inner rounded stadium/oval cutout
            inner_2d.append((rx * ca, rz * sa))
            # Ray-box intersection to panel rectangle perimeter for clean quad rays
            tx = hw / abs(ca) if abs(ca) > 1e-6 else 1e9
            tz = hh / abs(sa) if abs(sa) > 1e-6 else 1e9
            t = min(tx, tz)
            outer_2d.append((ca * t, sa * t))

        front_out = [self.bm.verts.new(m @ Vector((x, -ht, z))) for x, z in outer_2d]
        front_in = [self.bm.verts.new(m @ Vector((x, -ht, z))) for x, z in inner_2d]
        back_out = [self.bm.verts.new(m @ Vector((x, +ht, z))) for x, z in outer_2d]
        back_in = [self.bm.verts.new(m @ Vector((x, +ht, z))) for x, z in inner_2d]

        midx = self._mat_idx(mat)
        all_faces = []
        f_front, f_back, f_rim_out, f_rim_in = [], [], [], []
        for i in range(n):
            ni = (i + 1) % n
            ox0, oz0 = outer_2d[i]
            ox1, oz1 = outer_2d[ni]
            ix0, iz0 = inner_2d[i]
            ix1, iz1 = inner_2d[ni]

            # Front face (-Y outward)
            ff = self._make_face(
                [front_out[i], front_out[ni], front_in[ni], front_in[i]],
                ((ox0 + hw, oz0 + hh), (ox1 + hw, oz1 + hh),
                 (ix1 + hw, iz1 + hh), (ix0 + hw, iz0 + hh)),
                midx, smooth=False,
            )
            if ff:
                f_front.append(ff)

            # Back face (+Y outward)
            fb = self._make_face(
                [back_out[ni], back_out[i], back_in[i], back_in[ni]],
                ((ox1 + hw, oz1 + hh), (ox0 + hw, oz0 + hh),
                 (ix0 + hw, iz0 + hh), (ix1 + hw, iz1 + hh)),
                midx, smooth=False,
            )
            if fb:
                f_back.append(fb)

            # Outer perimeter rim
            seg_o = math.hypot(ox1 - ox0, oz1 - oz0)
            fo = self._make_face(
                [front_out[ni], front_out[i], back_out[i], back_out[ni]],
                ((0.0, 0.0), (seg_o, 0.0), (seg_o, thickness), (0.0, thickness)),
                midx, smooth=False,
            )
            if fo:
                f_rim_out.append(fo)

            # Inner handle wall
            seg_i = math.hypot(ix1 - ix0, iz1 - iz0)
            fi = self._make_face(
                [front_in[i], front_in[ni], back_in[ni], back_in[i]],
                ((0.0, 0.0), (seg_i, 0.0), (seg_i, thickness), (0.0, thickness)),
                midx, smooth=True,
            )
            if fi:
                f_rim_in.append(fi)

        self._register_island(mat, atlas, f_front)
        self._register_island(mat, atlas, f_back)
        for fo in f_rim_out:
            self._register_island(mat, atlas, [fo])
        self._register_island(mat, atlas, f_rim_in)

        all_faces.extend(f_front)
        all_faces.extend(f_back)
        all_faces.extend(f_rim_out)
        all_faces.extend(f_rim_in)
        self._ensure_closed_outward(all_faces)

    # ------------------------------------------------------------------
    # Deterministic Non-Overlapping Shelf UV Packer
    # ------------------------------------------------------------------

    @staticmethod
    def _try_shelf_pack(items, scale, width, height, pad):
        x = 0.0
        y = 0.0
        row_h = 0.0
        placements = []
        for idx, iw, ih in items:
            sw = iw * scale
            sh = ih * scale
            if sw > width + 1e-9 or sh > height + 1e-9:
                return None
            if x > 0.0 and x + sw > width + 1e-9:
                x = 0.0
                y += row_h + pad
                row_h = 0.0
            if y + sh > height + 1e-9:
                return None
            placements.append((idx, x, y))
            x += sw + pad
            if sh > row_h:
                row_h = sh
        return placements

    def pack_uvs(self):
        """
        Assign final UVs per material:
          - Seamless tiling materials (TILE_SIZES_M): world-scaled UVs in metres / tile_size
            (may exceed [0, 1]), guaranteed non-mirrored (positive 2D signed UV area).
          - mat_foam (2-zone V-tiling atlas): U mapped inside white/black half [u0, u1],
            V world-scaled in metres / FOAM_TILE_V_M (seamless vertical repeat).
          - Non-tiling atlases (mat_camera, mat_accents): non-overlapping shelf pack in [0, 1].
        """
        uv_layer = self.uv_layer
        groups = {}
        for mat_name, atlas_rect, fit_full, faces in self.islands:
            valid = [f for f in faces if f.is_valid]
            if not valid:
                continue
            key = (mat_name, atlas_rect)
            groups.setdefault(key, []).append((fit_full, valid))

        def _fix_mirrored_face_uv(face, u_center=None):
            loops = face.loops
            n = len(loops)
            if n < 3:
                return
            area2 = 0.0
            for i in range(n):
                u0_a, v0_a = loops[i][uv_layer].uv
                u1_a, v1_a = loops[(i + 1) % n][uv_layer].uv
                area2 += u0_a * v1_a - u1_a * v0_a
            if area2 < -1e-10:
                c = u_center if u_center is not None else sum(l[uv_layer].uv.x for l in loops) / n
                for l in loops:
                    l[uv_layer].uv.x = 2.0 * c - l[uv_layer].uv.x

        for (mat_name, (u0, v0, u1, v1)), group in groups.items():
            # 1. Seamless world-scaled tiling materials (UVs in metres / tile_size)
            if mat_name in TILE_SIZES_M:
                inv_tile = 1.0 / TILE_SIZES_M[mat_name]
                for _ff, faces in group:
                    us = [l[uv_layer].uv.x for f in faces for l in f.loops]
                    vs = [l[uv_layer].uv.y for f in faces for l in f.loops]
                    min_u, min_v = min(us), min(vs)
                    for f in faces:
                        for l in f.loops:
                            l[uv_layer].uv = (
                                (l[uv_layer].uv.x - min_u) * inv_tile,
                                (l[uv_layer].uv.y - min_v) * inv_tile,
                            )
                        _fix_mirrored_face_uv(f)
                continue

            # 2. mat_foam: U fits inside white/black half [u0, u1], V tiles seamlessly in metres
            if mat_name == "mat_foam":
                margin = 0.01
                iu0, iu1 = u0 + margin, u1 - margin
                W = iu1 - iu0
                inv_v = 1.0 / FOAM_TILE_V_M
                for _ff, faces in group:
                    us = [l[uv_layer].uv.x for f in faces for l in f.loops]
                    vs = [l[uv_layer].uv.y for f in faces for l in f.loops]
                    min_u, max_u = min(us), max(us)
                    min_v = min(vs)
                    du = max(max_u - min_u, 1e-4)
                    # Keep physical width proportion for thin edges (don't over-stretch tiny bevels)
                    scale_u = min(W / du, W / 1.20)
                    for f in faces:
                        for l in f.loops:
                            nu = iu0 + (l[uv_layer].uv.x - min_u) * scale_u
                            nv = (l[uv_layer].uv.y - min_v) * inv_v
                            l[uv_layer].uv = (max(iu0, min(iu1, nu)), nv)
                        _fix_mirrored_face_uv(f, u_center=0.5 * (iu0 + iu1))
                continue

            # 3. Non-tiling atlases (mat_camera, mat_accents): shelf pack strictly inside [u0, u1] x [v0, v1]
            rw = u1 - u0
            rh = v1 - v0
            margin = min(0.008 * min(rw, rh), 0.012)
            iu0, iv0 = u0 + margin, v0 + margin
            W, H = rw - 2.0 * margin, rh - 2.0 * margin

            # Fast path: single fit_full island (e.g., lens glass, LCD, reflector face)
            if len(group) == 1 and group[0][0]:
                faces = group[0][1]
                us = [l[uv_layer].uv.x for f in faces for l in f.loops]
                vs = [l[uv_layer].uv.y for f in faces for l in f.loops]
                min_u, max_u = min(us), max(us)
                min_v, max_v = min(vs), max(vs)
                du = max(max_u - min_u, 1e-6)
                dv = max(max_v - min_v, 1e-6)
                for f in faces:
                    for l in f.loops:
                        nu = iu0 + ((l[uv_layer].uv.x - min_u) / du) * W
                        nv = iv0 + ((l[uv_layer].uv.y - min_v) / dv) * H
                        l[uv_layer].uv = (
                            max(u0 + 1e-4, min(u1 - 1e-4, nu)),
                            max(v0 + 1e-4, min(v1 - 1e-4, nv)),
                        )
                continue

            # Measure every island
            bounds = []
            for _ff, faces in group:
                us = [l[uv_layer].uv.x for f in faces for l in f.loops]
                vs = [l[uv_layer].uv.y for f in faces for l in f.loops]
                min_u, max_u = min(us), max(us)
                min_v, max_v = min(vs), max(vs)
                iw = max(max_u - min_u, 1e-4)
                ih = max(max_v - min_v, 1e-4)
                bounds.append((min_u, min_v, iw, ih, faces))

            sorted_items = sorted(
                [(i, b[2], b[3]) for i, b in enumerate(bounds)],
                key=lambda t: (-t[2], -t[1]),
            )
            max_w = max(t[1] for t in sorted_items)
            max_h = max(t[2] for t in sorted_items)
            total_area = sum(t[1] * t[2] for t in sorted_items)
            hi = min(W / max_w, H / max_h, math.sqrt((W * H) / max(total_area, 1e-8))) * 1.05

            n_isl = len(sorted_items)
            pad_candidates = [
                min(0.004 * min(W, H), 0.12 * min(W, H) / max(1.0, math.sqrt(n_isl))),
                0.001 * min(W, H),
                0.0,
            ]
            best_scale = 0.0
            best_place = None
            for pad in pad_candidates:
                lo, cur_hi = 0.0, hi
                cur_place = None
                for _ in range(22):
                    mid = 0.5 * (lo + cur_hi)
                    pl = self._try_shelf_pack(sorted_items, mid, W, H, pad)
                    if pl is not None:
                        lo = mid
                        cur_place = pl
                    else:
                        cur_hi = mid
                if cur_place is not None and lo > 0.0:
                    best_scale = lo
                    best_place = cur_place
                    break

            if best_place is None:
                # Emergency uniform grid fallback (should never trigger)
                cols = max(1, int(math.ceil(math.sqrt(n_isl))))
                rows = max(1, int(math.ceil(n_isl / cols)))
                cw, ch = W / cols, H / rows
                for k, (min_u, min_v, iw, ih, faces) in enumerate(bounds):
                    col = k % cols
                    row = k // cols
                    sc = min(cw / iw, ch / ih) * 0.96
                    ox = iu0 + col * cw
                    oy = iv0 + row * ch
                    for f in faces:
                        for l in f.loops:
                            nu = ox + (l[uv_layer].uv.x - min_u) * sc
                            nv = oy + (l[uv_layer].uv.y - min_v) * sc
                            l[uv_layer].uv = (
                                max(u0 + 1e-4, min(u1 - 1e-4, nu)),
                                max(v0 + 1e-4, min(v1 - 1e-4, nv)),
                            )
            else:
                for idx, px, py in best_place:
                    min_u, min_v, _iw, _ih, faces = bounds[idx]
                    ox = iu0 + px
                    oy = iv0 + py
                    for f in faces:
                        for l in f.loops:
                            nu = ox + (l[uv_layer].uv.x - min_u) * best_scale
                            nv = oy + (l[uv_layer].uv.y - min_v) * best_scale
                            l[uv_layer].uv = (
                                max(u0 + 1e-4, min(u1 - 1e-4, nu)),
                                max(v0 + 1e-4, min(v1 - 1e-4, nv)),
                            )

    # ------------------------------------------------------------------
    # Finalization: Cleanup, Grounding, Custom Split Normals, Object
    # ------------------------------------------------------------------

    def finalize(self, materials_dict, smooth_angle_deg=42.0, snap_z_to_zero=True,
                 light_anchor=None):
        """
        Clean mesh, snap floor contact to z=0, pack UVs, write custom split normals,
        create its own collection + object with identity transform.
        Returns (obj, adjusted_light_anchor).
        """
        bm = self.bm

        # 1. Remove zero-area faces
        zero_faces = [f for f in bm.faces if f.calc_area() < 1e-8]
        if zero_faces:
            bmesh.ops.delete(bm, geom=zero_faces, context='FACES_ONLY')

        # 2. Ensure zero n-gons (triangulate any face with > 4 verts)
        ngons = [f for f in bm.faces if len(f.verts) > 4]
        if ngons:
            bmesh.ops.triangulate(bm, faces=ngons, quad_method='BEAUTY', ngon_method='BEAUTY')

        # 3. Remove any loose edges or loose vertices
        loose_edges = [e for e in bm.edges if len(e.link_faces) == 0]
        if loose_edges:
            bmesh.ops.delete(bm, geom=loose_edges, context='EDGES_ONLY')
        loose_verts = [v for v in bm.verts if len(v.link_faces) == 0]
        if loose_verts:
            bmesh.ops.delete(bm, geom=loose_verts, context='VERTS')

        # 4. Snap floor contact to z = 0.0000
        anchor_out = dict(light_anchor) if light_anchor is not None else None
        if snap_z_to_zero and len(bm.verts) > 0:
            min_z = min(v.co.z for v in bm.verts)
            if abs(min_z) > 1e-6:
                for v in bm.verts:
                    v.co.z -= min_z
                if anchor_out is not None:
                    pos = list(anchor_out["position"])
                    pos[2] = round(pos[2] - min_z, 4)
                    anchor_out["position"] = pos

        # 5. Pack non-overlapping UVs strictly in [0, 1]
        self.pack_uvs()

        # 6. Compact used material slots
        used_indices = sorted({f.material_index for f in bm.faces})
        remap = {old_i: new_i for new_i, old_i in enumerate(used_indices)}
        used_mats = [self.mat_list[old_i] for old_i in used_indices]
        for f in bm.faces:
            f.material_index = remap[f.material_index]

        # 7. Mark sharp edges so custom split normals keep hard edges crisp
        bm.normal_update()
        thresh = math.radians(smooth_angle_deg)
        for e in bm.edges:
            if len(e.link_faces) != 2:
                e.smooth = False
            else:
                f0, f1 = e.link_faces[0], e.link_faces[1]
                if (not f0.smooth) or (not f1.smooth) or (e in self.force_sharp_edges):
                    e.smooth = False
                elif e.calc_face_angle(0.0) > thresh:
                    e.smooth = False
                else:
                    e.smooth = True

        # 8. Convert to Mesh datablock
        mesh = bpy.data.meshes.new(self.name)
        bm.to_mesh(mesh)
        bm.free()

        for mname in used_mats:
            mesh.materials.append(materials_dict[mname])

        mesh.update()

        # 9. Bake corner normals into explicit custom split normals (Blender 4.1 - 5.2+)
        try:
            if hasattr(mesh, "corner_normals") and hasattr(mesh, "normals_split_custom_set"):
                if len(mesh.corner_normals) == len(mesh.loops) and len(mesh.loops) > 0:
                    cnorms = [tuple(cn.vector) for cn in mesh.corner_normals]
                    mesh.normals_split_custom_set(cnorms)
        except Exception as exc:
            print(f"[warn] {self.name}: could not set custom split normals: {exc}")

        mesh.update()

        # 10. Create dedicated collection and object with identity transform
        col = bpy.data.collections.new(self.name)
        bpy.context.scene.collection.children.link(col)
        obj = bpy.data.objects.new(self.name, mesh)
        obj.location = (0.0, 0.0, 0.0)
        obj.rotation_euler = (0.0, 0.0, 0.0)
        obj.scale = (1.0, 1.0, 1.0)
        col.objects.link(obj)
        return obj, anchor_out


# =============================================================================
# Shared Studio Hardware Sub-Builders
# =============================================================================

def add_light_stand(mb, height=1.85, base_radius=0.44, center_xy=(0.0, 0.0),
                    leg_offset_deg=-90.0, heavy=False, add_baby_pin=False):
    """
    Build an adjustable 3-section studio light stand grounded at z = 0.0.
    By default one leg points straight forward (-Y, -90 deg) under the load.
    """
    cx, cy = center_xy
    r_scale = 1.25 if heavy else 1.0

    # Central lower collar (low studio flat-base stance at z=0.042 so sandbags drape cleanly over spreaders)
    z_low = 0.042
    z_hub = 0.44
    mb.add_cylinder(0.022 * r_scale, 0.044, segments=12,
                    matrix=Matrix.Translation((cx, cy, z_low - 0.020)),
                    mat="mat_metal_black")
    mb.add_cylinder(0.024 * r_scale, 0.06, segments=12,
                    matrix=Matrix.Translation((cx, cy, z_hub - 0.03)),
                    mat="mat_metal_black")
    # Knurled locking knob on upper hub
    mb.add_cylinder(0.006, 0.022, segments=8,
                    matrix=Matrix.Translation((cx + 0.022 * r_scale, cy, z_hub))
                    @ Matrix.Rotation(math.pi * 0.5, 4, 'Y'),
                    mat="mat_metal_chrome")
    mb.add_cylinder(0.013, 0.020, segments=10,
                    matrix=Matrix.Translation((cx + 0.022 * r_scale + 0.020, cy, z_hub))
                    @ Matrix.Rotation(math.pi * 0.5, 4, 'Y'),
                    mat="mat_rubber_black")

    # 3 splayed tubular legs + low horizontal spreader struts (z=0.042) + rubber feet
    # Compute exact leg radius where each leg passes through z = z_low
    t_spreader = (z_hub - z_low) / (z_hub - 0.016)
    r_spreader = 0.020 * r_scale + t_spreader * (base_radius - 0.020 * r_scale)
    for k in range(3):
        ang = math.radians(leg_offset_deg + k * 120.0)
        dx, dy = math.cos(ang), math.sin(ang)
        p_top = Vector((cx + dx * 0.020 * r_scale, cy + dy * 0.020 * r_scale, z_hub))
        p_foot = Vector((cx + dx * base_radius, cy + dy * base_radius, 0.016))
        mb.add_strut(p_top, p_foot, 0.010 * r_scale, 0.009 * r_scale,
                     segments=10, mat="mat_metal_black")
        # Rubber foot resting flush at z = 0.000
        mb.add_frustum(0.015 * r_scale, 0.012 * r_scale, 0.024, segments=10,
                       matrix=Matrix.Translation((p_foot.x, p_foot.y, 0.0)),
                       mat="mat_rubber_black")
        # Low horizontal spreader bar from lower collar straight out to the leg near the foot
        p_col = Vector((cx + dx * 0.020 * r_scale, cy + dy * 0.020 * r_scale, z_low))
        p_leg = Vector((cx + dx * r_spreader, cy + dy * r_spreader, z_low))
        mb.add_strut(p_col, p_leg, 0.0065 * r_scale, 0.0065 * r_scale,
                     segments=8, mat="mat_metal_black")

    # 3 telescopic vertical riser sections
    z1 = min(height * 0.48, z_hub + 0.65)
    z2 = min(height * 0.78, z1 + 0.60)
    mb.add_cylinder(0.016 * r_scale, max(0.05, z1 - z_low), segments=12,
                    matrix=Matrix.Translation((cx, cy, z_low)),
                    mat="mat_metal_black")
    mb.add_cylinder(0.013 * r_scale, max(0.05, z2 - z1), segments=12,
                    matrix=Matrix.Translation((cx, cy, z1)),
                    mat="mat_metal_black")
    mb.add_cylinder(0.010 * r_scale, max(0.05, height - z2), segments=12,
                    matrix=Matrix.Translation((cx, cy, z2)),
                    mat="mat_metal_chrome" if not heavy else "mat_metal_black")

    # Locking collars + knurled knobs at each riser joint
    for zj, rad in ((z1, 0.021 * r_scale), (z2, 0.018 * r_scale)):
        mb.add_cylinder(rad, 0.052, segments=12,
                        matrix=Matrix.Translation((cx, cy, zj - 0.026)),
                        mat="mat_metal_black")
        mb.add_cylinder(0.005, 0.020, segments=8,
                        matrix=Matrix.Translation((cx + rad * 0.8, cy, zj))
                        @ Matrix.Rotation(math.pi * 0.5, 4, 'Y'),
                        mat="mat_metal_chrome")
        mb.add_cylinder(0.012, 0.018, segments=10,
                        matrix=Matrix.Translation((cx + rad * 0.8 + 0.018, cy, zj))
                        @ Matrix.Rotation(math.pi * 0.5, 4, 'Y'),
                        mat="mat_rubber_black")

    if add_baby_pin:
        mb.add_cylinder(0.013, 0.030, segments=12,
                        matrix=Matrix.Translation((cx, cy, height)),
                        mat="mat_metal_black")
        mb.add_cylinder(0.008, 0.065, segments=12,
                        matrix=Matrix.Translation((cx, cy, height + 0.030)),
                        mat="mat_metal_chrome")
        # Neck groove collar on baby pin
        mb.add_cylinder(0.010, 0.012, segments=12,
                        matrix=Matrix.Translation((cx, cy, height + 0.088)),
                        mat="mat_metal_chrome")


def add_c_stand(mb, height=1.85, base_radius=0.43, center_xy=(0.0, 0.0)):
    """
    Build a classic cinema chrome C-stand with 3 staggered-height turtle base legs,
    rubber tips, chrome riser column, and heavy T-handle locking collars.
    """
    cx, cy = center_xy
    # Central base sleeve
    mb.add_cylinder(0.022, 0.14, segments=14,
                    matrix=Matrix.Translation((cx, cy, 0.02)),
                    mat="mat_metal_chrome")

    # 3 staggered-height legs (signature C-stand silhouette)
    leg_specs = [
        (-90.0, 0.042, base_radius),
        (30.0, 0.072, base_radius * 0.96),
        (150.0, 0.102, base_radius * 0.92),
    ]
    for deg, z_leg, rad in leg_specs:
        ang = math.radians(deg)
        dx, dy = math.cos(ang), math.sin(ang)
        p0 = Vector((cx, cy, z_leg))
        p1 = Vector((cx + dx * (rad - 0.03), cy + dy * (rad - 0.03), z_leg))
        p2 = Vector((cx + dx * rad, cy + dy * rad, 0.014))
        mb.add_strut(p0, p1, 0.011, 0.011, segments=10, mat="mat_metal_chrome")
        mb.add_strut(p1, p2, 0.011, 0.010, segments=10, mat="mat_metal_chrome")
        # Rubber foot tip grounded at z = 0.0
        mb.add_cylinder(0.013, 0.022, segments=10,
                        matrix=Matrix.Translation((p2.x, p2.y, 0.0)),
                        mat="mat_rubber_black")

    # 3-section chrome riser column
    z1 = min(height * 0.55, 1.05)
    z2 = min(height * 0.80, 1.50)
    mb.add_cylinder(0.017, z1 - 0.12, segments=14,
                    matrix=Matrix.Translation((cx, cy, 0.12)),
                    mat="mat_metal_chrome")
    mb.add_cylinder(0.013, z2 - z1, segments=14,
                    matrix=Matrix.Translation((cx, cy, z1)),
                    mat="mat_metal_chrome")
    mb.add_cylinder(0.010, max(0.05, height - z2), segments=12,
                    matrix=Matrix.Translation((cx, cy, z2)),
                    mat="mat_metal_chrome")

    # Classic C-stand knurled collars with cross T-handles
    for zj, r_col in ((z1, 0.023), (z2, 0.019)):
        mb.add_cylinder(r_col, 0.055, segments=14,
                        matrix=Matrix.Translation((cx, cy, zj - 0.027)),
                        mat="mat_metal_black")
        # Stem + cross-T bar
        mb.add_strut((cx + r_col * 0.7, cy, zj), (cx + r_col + 0.045, cy, zj),
                     0.005, 0.005, segments=8, mat="mat_metal_chrome")
        mb.add_strut((cx + r_col + 0.045, cy - 0.032, zj),
                     (cx + r_col + 0.045, cy + 0.032, zj),
                     0.006, 0.006, segments=8, mat="mat_metal_chrome")


def add_strobe_head(mb, hm, stand_top_z=None, mount_world_xy=(0.0, 0.0)):
    """
    Build a realistic Bowens-mount monolight strobe body in head-local coordinates
    (transformed by `hm`, where local +Z points along emitting direction, local 0 is
    the pivot above the stand mount, and speedring sits at local z = +0.11).
    """
    # Tilt bracket collar connecting stand top to strobe bottom
    if stand_top_z is not None:
        pivot_w = hm @ Vector((0.0, 0.0, 0.0))
        mb.add_strut((mount_world_xy[0], mount_world_xy[1], stand_top_z - 0.02),
                     (pivot_w.x, pivot_w.y, pivot_w.z - 0.05),
                     0.016, 0.016, segments=12, mat="mat_metal_black")
    # Yoke knuckle & locking ratchet lever
    mb.add_box((0.042, 0.075, 0.055), matrix=hm, center=(0.0, -0.068, -0.01),
               mat="mat_metal_black")
    mb.add_strut(hm @ Vector((0.024, -0.070, -0.01)),
                 hm @ Vector((0.052, -0.115, -0.03)),
                 0.006, 0.009, segments=8, mat="mat_rubber_black")

    # Main cylindrical monolight body (local z = -0.16 .. +0.08)
    mb.add_cylinder(0.064, 0.24, segments=16, matrix=hm, z0=-0.16,
                    mat="mat_metal_black")
    # Rear rounded cap + control backplate
    mb.add_frustum(0.056, 0.064, 0.022, segments=16, matrix=hm, z0=-0.182,
                   mat="mat_rubber_black")
    # Rear grab handle U-bar
    mb.add_box((0.070, 0.014, 0.014), matrix=hm, center=(0.0, 0.020, -0.212),
               mat="mat_metal_black")
    mb.add_strut(hm @ Vector((-0.030, 0.020, -0.18)),
                 hm @ Vector((-0.030, 0.020, -0.212)),
                 0.006, 0.006, segments=8, mat="mat_metal_black")
    mb.add_strut(hm @ Vector((0.030, 0.020, -0.18)),
                 hm @ Vector((0.030, 0.020, -0.212)),
                 0.006, 0.006, segments=8, mat="mat_metal_black")

    # Chrome cooling accent ring & Bowens speedring flange (local z = +0.08 .. +0.12)
    mb.add_cylinder(0.067, 0.014, segments=16, matrix=hm, z0=0.065,
                    mat="mat_metal_chrome")
    mb.add_frustum(0.066, 0.082, 0.040, segments=16, matrix=hm, z0=0.080,
                   mat="mat_metal_black")


def add_rect_softbox_head(mb, hm, width, height, depth, recess=0.042):
    """
    Build a slightly bowed 4-sided rectangular softbox (or stripbox) starting at
    the strobe speedring (local z = 0.11) and ending at local z = 0.11 + depth.
    Returns (emitter_center_world, emitter_dir_world).
    """
    z_start = 0.11
    z_end = z_start + depth
    z_diff = z_end - recess

    # Build 4 profile rings (speedring -> curved belly -> diffuser lip -> front rim)
    hw, hh = width * 0.5, height * 0.5
    ring_specs = [
        (z_start, 0.072, 0.072),
        (z_start + depth * 0.32, hw * 0.62, hh * 0.62),
        (z_start + depth * 0.68, hw * 0.94, hh * 0.94),
        (z_end, hw, hh),
    ]

    # 8-vertex rings (rounded chamfered rectangle corners) for crisp tensioned softbox silhouette
    def rect_ring(z_val, rx, ry, corner=0.10):
        cx = rx * (1.0 - corner)
        cy = ry * (1.0 - corner)
        pts_2d = [
            (-cx, -ry), (cx, -ry),
            (rx, -cy), (rx, cy),
            (cx, ry), (-cx, ry),
            (-rx, cy), (-rx, -cy),
        ]
        return [hm @ Vector((x, y, z_val)) for x, y in pts_2d]

    outer_rings = [rect_ring(z, rx, ry, corner=0.14 if i == 0 else 0.04)
                   for i, (z, rx, ry) in enumerate(ring_specs)]
    mb.add_loft_rings(outer_rings, mat="mat_fabric_black", smooth=False, closed_u=True)

    # Front black spill-control lip (thickness + inner recess back to diffuser plane)
    lip_t = 0.012
    front_outer = outer_rings[-1]
    front_inner = rect_ring(z_end, hw - lip_t, hh - lip_t, corner=0.04)
    recess_inner = rect_ring(z_diff, hw - lip_t * 1.1, hh - lip_t * 1.1, corner=0.04)
    mb.add_loft_rings([front_outer, front_inner, recess_inner],
                      mat="mat_fabric_black", smooth=False, closed_u=True)

    # Flat recessed emitting diffuser face (mat_diffuser, world-scaled proportional UVs)
    dw, dh = hw - lip_t * 1.05, hh - lip_t * 1.05
    p0 = hm @ Vector((-dw, -dh, z_diff))
    p1 = hm @ Vector((+dw, -dh, z_diff))
    p2 = hm @ Vector((+dw, +dh, z_diff))
    p3 = hm @ Vector((-dw, +dh, z_diff))
    emit_dir = (hm.to_3x3() @ Vector((0.0, 0.0, 1.0))).normalized()
    mb.add_quad(p0, p1, p2, p3, mat="mat_diffuser", atlas=FULL_UV,
                expected_normal=emit_dir, smooth=False, fit_full=False)

    emit_center = hm @ Vector((0.0, 0.0, z_diff))
    return emit_center, emit_dir


# =============================================================================
# 23 Modular Piece Builders (`ip_*`)
# =============================================================================

def build_ip_sweep_paper(mats):
    """
    1. ip_sweep_paper: 6.0 m wide x 3.6 m tall seamless paper sweep with 4.0 m floor run,
    0.90 m smooth cove radius, and free-standing dual heavy background stands + crossbar.
    """
    mb = MeshBuilder("ip_sweep_paper")

    width = 6.00
    hw = width * 0.5
    cove_r = 0.90
    paper_t = 0.0012  # thin 1.2 mm sheet so standing props show no visible sink
    y_front = -2.25
    y_cove_start = 0.85   # flat floor run = 3.10 m; cove reaches y_wall = 1.75 (total paper depth = 4.00 m)
    y_wall = y_cove_start + cove_r
    z_top = 3.62

    # Build continuous 2D profile (y, z) along the paper front surface + outward normal (ny, nz)
    profile = []
    # Flat floor from y_front to y_cove_start (4 subdivisions for clean lighting)
    for k in range(5):
        y = y_front + (y_cove_start - y_front) * (k / 4.0)
        profile.append((y, paper_t, 0.0, 1.0))
    # Smooth 90-deg cove arc (16 steps)
    cove_steps = 16
    for k in range(1, cove_steps + 1):
        ang = (math.pi * 0.5) * (k / cove_steps)
        # Center of cove circle at (y_cove_start, cove_r)
        # Normal points inward toward center: (-sin(ang), +cos(ang))
        sa, ca = math.sin(ang), math.cos(ang)
        y = y_cove_start + (cove_r - paper_t) * sa
        z = cove_r - (cove_r - paper_t) * ca
        profile.append((y, z, -sa, ca))
    # Vertical back wall up to z_top (5 subdivisions)
    for k in range(1, 6):
        z = cove_r + (z_top - cove_r) * (k / 5.0)
        profile.append((y_wall - paper_t, z, -1.0, 0.0))

    # Create solid 4 mm thick swept paper ribbon (front, back, left/right/front/top edges)
    n_x = 12
    n_p = len(profile)
    xs = [-hw + width * (i / n_x) for i in range(n_x + 1)]
    s_arc = [0.0]
    for j in range(1, n_p):
        s_arc.append(s_arc[-1] + math.hypot(profile[j][0] - profile[j - 1][0],
                                            profile[j][1] - profile[j - 1][1]))

    front_grid = []
    back_grid = []
    for j, (py, pz, ny, nz) in enumerate(profile):
        by = py - ny * paper_t
        bz = max(0.0, pz - nz * paper_t)
        front_row = []
        back_row = []
        for x in xs:
            front_row.append(mb.bm.verts.new(Vector((x, py, pz))))
            back_row.append(mb.bm.verts.new(Vector((x, by, bz))))
        front_grid.append(front_row)
        back_grid.append(back_row)

    midx_p = mb._mat_idx("mat_paper")
    front_faces = []
    back_faces = []
    for j in range(n_p - 1):
        for i in range(n_x):
            u0, u1 = xs[i] + hw, xs[i + 1] + hw
            v0, v1 = s_arc[j], s_arc[j + 1]
            ff = mb._make_face(
                [front_grid[j][i], front_grid[j][i + 1],
                 front_grid[j + 1][i + 1], front_grid[j + 1][i]],
                ((u0, v0), (u1, v0), (u1, v1), (u0, v1)),
                midx_p, smooth=True,
            )
            if ff:
                front_faces.append(ff)
            fb = mb._make_face(
                [back_grid[j][i + 1], back_grid[j][i],
                 back_grid[j + 1][i], back_grid[j + 1][i + 1]],
                ((u0, v0), (u1, v0), (u1, v1), (u0, v1)),
                midx_p, smooth=True,
            )
            if fb:
                back_faces.append(fb)

    # Cap left, right, front, top thin edges
    edge_faces = []
    for j in range(n_p - 1):
        # Left edge (-X)
        fl = mb._make_face(
            [back_grid[j][0], front_grid[j][0], front_grid[j + 1][0], back_grid[j + 1][0]],
            ((0, s_arc[j]), (paper_t, s_arc[j]), (paper_t, s_arc[j + 1]), (0, s_arc[j + 1])),
            midx_p, smooth=False,
        )
        # Right edge (+X)
        fr = mb._make_face(
            [front_grid[j][-1], back_grid[j][-1], back_grid[j + 1][-1], front_grid[j + 1][-1]],
            ((0, s_arc[j]), (paper_t, s_arc[j]), (paper_t, s_arc[j + 1]), (0, s_arc[j + 1])),
            midx_p, smooth=False,
        )
        if fl:
            edge_faces.append(fl)
        if fr:
            edge_faces.append(fr)
    for i in range(n_x):
        # Front leading edge (-Y)
        ff0 = mb._make_face(
            [back_grid[0][i], back_grid[0][i + 1], front_grid[0][i + 1], front_grid[0][i]],
            ((xs[i] + hw, 0), (xs[i + 1] + hw, 0), (xs[i + 1] + hw, paper_t), (xs[i] + hw, paper_t)),
            midx_p, smooth=False,
        )
        # Top edge (+Z)
        ft0 = mb._make_face(
            [front_grid[-1][i], front_grid[-1][i + 1], back_grid[-1][i + 1], back_grid[-1][i]],
            ((xs[i] + hw, 0), (xs[i + 1] + hw, 0), (xs[i + 1] + hw, paper_t), (xs[i] + hw, paper_t)),
            midx_p, smooth=False,
        )
        if ff0:
            edge_faces.append(ff0)
        if ft0:
            edge_faces.append(ft0)

    mb._ensure_closed_outward(front_faces + back_faces + edge_faces)
    mb._register_island("mat_paper", FULL_UV, front_faces)
    mb._register_island("mat_paper", FULL_UV, back_faces)
    for ef in edge_faces:
        mb._register_island("mat_paper", FULL_UV, [ef])

    # Top wound paper roll cylinder along X (centered behind the hanging sheet)
    roll_r = 0.062
    roll_y = y_wall + roll_r - paper_t
    roll_z = z_top
    m_x = Matrix.Translation((-hw, roll_y, roll_z)) @ Matrix.Rotation(math.pi * 0.5, 4, 'Y')
    mb.add_cylinder(roll_r, width, segments=18, matrix=m_x, mat="mat_paper")

    # Cardboard core rings & heavy telescoping aluminum crossbar
    mb.add_cylinder(0.032, width + 0.08, segments=14,
                    matrix=Matrix.Translation((-hw - 0.04, roll_y, roll_z))
                    @ Matrix.Rotation(math.pi * 0.5, 4, 'Y'),
                    mat="mat_wood")
    stand_x = hw + 0.24
    mb.add_cylinder(0.020, (stand_x + 0.05) * 2.0, segments=14,
                    matrix=Matrix.Translation((-stand_x - 0.05, roll_y, roll_z))
                    @ Matrix.Rotation(math.pi * 0.5, 4, 'Y'),
                    mat="mat_metal_black")

    # Dual heavy-duty free-standing background stands at x = +/- stand_x
    for sx in (-stand_x, +stand_x):
        add_light_stand(mb, height=roll_z, base_radius=0.46,
                        center_xy=(sx, roll_y), leg_offset_deg=90.0, heavy=True)
        # Top crossbar saddle clamp
        mb.add_box((0.055, 0.055, 0.068), center=(sx, roll_y, roll_z), mat="mat_metal_black")
        mb.add_cylinder(0.010, 0.045, segments=8,
                        matrix=Matrix.Translation((sx, roll_y, roll_z + 0.034)),
                        mat="mat_metal_chrome")

    return mb.finalize(mats, smooth_angle_deg=42.0)


def build_ip_cyc(mats):
    """
    2. ip_cyc: 8.0 m wide x 4.0 m high x 5.0 m deep infinity cyclorama with curved coves
    along the floor-to-wall seam AND curved vertical corners on BOTH left and right sides.
    Solid 0.14 m architectural plaster shell so it never disappears from behind.
    """
    mb = MeshBuilder("ip_cyc")

    outer_hw = 4.00
    wall_t = 0.14
    inner_hw = outer_hw - wall_t   # 3.86
    y_front = -2.50
    y_wing_end = -0.30
    y_back_outer = 2.50
    y_back_inner = y_back_outer - wall_t  # 2.36
    height = 4.00
    floor_t = 0.0012  # thin 1.2 mm floor sheet so standing props show no visible sink

    r_horiz = 1.15
    r_vert = 0.85  # r_horiz > r_vert => inner floor corner radius = 0.30 m > 0 (zero pinching!)

    # Plan-view U-curve along the inner wall line: list of (wx, wy, nx, ny)
    u_pts = []
    cx_l = -(inner_hw - r_horiz)   # -2.71
    cx_r = +(inner_hw - r_horiz)   # +2.71
    cy_c = y_back_inner - r_horiz  # +1.21

    # Left wing straight (3 segs)
    for k in range(3):
        t = k / 3.0
        u_pts.append((-inner_hw, y_wing_end + (cy_c - y_wing_end) * t, 1.0, 0.0))
    # Left 90-deg corner arc (8 segs: 180 deg -> 90 deg)
    for k in range(8):
        ang = math.pi - (math.pi * 0.5) * (k / 8.0)
        ca, sa = math.cos(ang), math.sin(ang)
        u_pts.append((cx_l + r_horiz * ca, cy_c + r_horiz * sa, -ca, -sa))
    # Back straight wall (8 segs)
    for k in range(8):
        t = k / 8.0
        u_pts.append((cx_l + (cx_r - cx_l) * t, y_back_inner, 0.0, -1.0))
    # Right 90-deg corner arc (8 segs: 90 deg -> 0 deg)
    for k in range(8):
        ang = (math.pi * 0.5) * (1.0 - k / 8.0)
        ca, sa = math.cos(ang), math.sin(ang)
        u_pts.append((cx_r + r_horiz * ca, cy_c + r_horiz * sa, -ca, -sa))
    # Right wing straight (3 segs + endpoint)
    for k in range(4):
        t = k / 3.0
        u_pts.append((+inner_hw, cy_c + (y_wing_end - cy_c) * t, -1.0, 0.0))

    n_u = len(u_pts)  # 31 columns

    # Cumulative horizontal distance along wall for UV
    u_arc = [0.0]
    for i in range(1, n_u):
        u_arc.append(u_arc[-1] + math.hypot(u_pts[i][0] - u_pts[i - 1][0],
                                            u_pts[i][1] - u_pts[i - 1][1]))

    # Vertical cove profile: (inward_offset, z) from wall top -> cove -> floor edge
    v_prof = [(0.0, height), (0.0, 2.40), (0.0, r_vert)]
    cove_steps = 8
    for k in range(1, cove_steps + 1):
        th = (math.pi * 0.5) * (k / cove_steps)
        off = r_vert * (1.0 - math.cos(th))
        z = floor_t + (r_vert - floor_t) * (1.0 - math.sin(th))
        v_prof.append((off, z))
    n_v = len(v_prof)  # 11 rows (row 10 sits on flat floor at z = floor_t)

    v_arc = [0.0]
    for j in range(1, n_v):
        v_arc.append(v_arc[-1] + math.hypot(v_prof[j][0] - v_prof[j - 1][0],
                                            v_prof[j][1] - v_prof[j - 1][1]))

    # Build inner curved wall + cove vertex grid
    inner_grid = []
    for j, (off, z) in enumerate(v_prof):
        row = []
        for wx, wy, nx, ny in u_pts:
            row.append(mb.bm.verts.new(Vector((wx + nx * off, wy + ny * off, z))))
        inner_grid.append(row)

    midx = mb._mat_idx("mat_plaster")
    v_tot = v_arc[-1]
    inner_faces = []
    for j in range(n_v - 1):
        for i in range(n_u - 1):
            # Inward-facing winding with upright positive-area UVs (v runs bottom-to-top, non-mirrored)
            f = mb._make_face(
                [inner_grid[j][i], inner_grid[j + 1][i],
                 inner_grid[j + 1][i + 1], inner_grid[j][i + 1]],
                ((u_arc[i], v_tot - v_arc[j]), (u_arc[i], v_tot - v_arc[j + 1]),
                 (u_arc[i + 1], v_tot - v_arc[j + 1]), (u_arc[i + 1], v_tot - v_arc[j])),
                midx, smooth=True,
            )
            if f:
                inner_faces.append(f)
    mb._register_island("mat_plaster", FULL_UV, inner_faces)

    # Outer architectural shell behind the U-wall (offset outward by -wall_t * normal)
    outer_top = []
    outer_bot = []
    for wx, wy, nx, ny in u_pts:
        ox = wx - nx * wall_t
        oy = wy - ny * wall_t
        outer_top.append(mb.bm.verts.new(Vector((ox, oy, height))))
        outer_bot.append(mb.bm.verts.new(Vector((ox, oy, 0.0))))

    outer_faces = []
    top_cap_faces = []
    for i in range(n_u - 1):
        # Back outer wall facing outward
        fo = mb._make_face(
            [outer_bot[i], outer_top[i], outer_top[i + 1], outer_bot[i + 1]],
            ((u_arc[i], 0.0), (u_arc[i], height), (u_arc[i + 1], height), (u_arc[i + 1], 0.0)),
            midx, smooth=True,
        )
        if fo:
            outer_faces.append(fo)
        # Top flat wall rim facing +Z
        ft = mb._make_face(
            [outer_top[i], inner_grid[0][i], inner_grid[0][i + 1], outer_top[i + 1]],
            ((u_arc[i], 0.0), (u_arc[i], wall_t), (u_arc[i + 1], wall_t), (u_arc[i + 1], 0.0)),
            midx, smooth=False,
        )
        if ft:
            top_cap_faces.append(ft)
    mb._register_island("mat_plaster", FULL_UV, outer_faces)
    mb._register_island("mat_plaster", FULL_UV, top_cap_faces)

    # Flat front floor connecting inner cove floor edge (inner_grid[-1]) cleanly to y = y_front
    # Star-shaped around (0, y_front) => strictly convex quads with zero crossings!
    front_x_span = inner_hw - 0.42  # +/-3.44 m; outer aprons bridge +/-3.44 .. +/-4.00 cleanly
    floor_mid_row = []
    floor_front_row = []
    for i in range(n_u):
        p_in = inner_grid[-1][i].co
        fx = -front_x_span + (2.0 * front_x_span) * (i / (n_u - 1))
        p_fr = Vector((fx, y_front, floor_t))
        p_md = p_in.lerp(p_fr, 0.5)
        floor_mid_row.append(mb.bm.verts.new(p_md))
        floor_front_row.append(mb.bm.verts.new(p_fr))

    # Left & right wing apron floor corners at y = y_front (x = +/- outer_hw)
    fl_wing_out = mb.bm.verts.new(Vector((-outer_hw, y_wing_end, floor_t)))
    fl_front_out = mb.bm.verts.new(Vector((-outer_hw, y_front, floor_t)))
    fr_wing_out = mb.bm.verts.new(Vector((+outer_hw, y_wing_end, floor_t)))
    fr_front_out = mb.bm.verts.new(Vector((+outer_hw, y_front, floor_t)))

    floor_faces = []
    for i in range(n_u - 1):
        for r0, r1 in ((inner_grid[-1], floor_mid_row), (floor_mid_row, floor_front_row)):
            vs = [r0[i], r1[i], r1[i + 1], r0[i + 1]]
            uvs = tuple((v.co.x + outer_hw, v.co.y - y_front) for v in vs)
            f = mb._make_face(vs, uvs, midx, smooth=True)
            if f:
                f.normal_update()
                if f.normal.z < 0.0:
                    f.normal_flip()
                floor_faces.append(f)

    # Left & right apron quads extending full width to +/- outer_hw
    for quad_vs in (
        [fl_wing_out, fl_front_out, floor_front_row[0], floor_mid_row[0]],
        [fl_wing_out, floor_mid_row[0], inner_grid[-1][0]],
        [fr_wing_out, floor_mid_row[-1], floor_front_row[-1], fr_front_out],
        [fr_wing_out, inner_grid[-1][-1], floor_mid_row[-1]],
    ):
        uvs = tuple((v.co.x + outer_hw, v.co.y - y_front) for v in quad_vs)
        f = mb._make_face(quad_vs, uvs, midx, smooth=False)
        if f:
            f.normal_update()
            if f.normal.z < 0.0:
                f.normal_flip()
            floor_faces.append(f)
    mb._register_island("mat_plaster", FULL_UV, floor_faces)

    # Clean vertical end-caps on the front cut faces of left (i=0) and right (i=-1) wings (y = y_wing_end)
    for side_idx, sign_x, wing_corner_v in ((0, -1.0, fl_wing_out), (n_u - 1, +1.0, fr_wing_out)):
        cap_faces = []
        # Fan cleanly from outer_bot[side_idx] / outer_top[side_idx] across the cove profile
        # Split into wall quad (j=0..2) + cove fan triangles (j=2..n_v-1) + floor step
        ox_edge = outer_hw * sign_x
        v_top_out = outer_top[side_idx]
        v_mid_out = mb.bm.verts.new(Vector((ox_edge, y_wing_end, r_vert)))
        v_bot_out = outer_bot[side_idx]

        # Upper vertical wall return (0 -> 1 -> 2)
        for j0, j1, ov0, ov1 in (
            (0, 1, v_top_out, mb.bm.verts.new(Vector((ox_edge, y_wing_end, 2.40)))),
        ):
            v_mid_hi = ov1
            vs1 = [v_top_out, inner_grid[0][side_idx], inner_grid[1][side_idx], v_mid_hi]
            vs2 = [v_mid_hi, inner_grid[1][side_idx], inner_grid[2][side_idx], v_mid_out]
            for vs in (vs1, vs2):
                uvs = tuple((abs(v.co.x), v.co.z) for v in vs)
                f = mb._make_face(vs, uvs, midx, smooth=False)
                if f:
                    f.normal_update()
                    if f.normal.y > 0.0:
                        f.normal_flip()
                    cap_faces.append(f)
        # Cove triangular fan from wing_corner_v (ox_edge, y_wing_end, floor_t)
        for j in range(2, n_v - 1):
            vs = [wing_corner_v, inner_grid[j][side_idx], inner_grid[j + 1][side_idx]]
            uvs = tuple((abs(v.co.x), v.co.z) for v in vs)
            f = mb._make_face(vs, uvs, midx, smooth=False)
            if f:
                f.normal_update()
                if f.normal.y > 0.0:
                    f.normal_flip()
                cap_faces.append(f)
        # Triangle filling between v_mid_out, inner_grid[2], wing_corner_v
        vs_tri = [v_mid_out, inner_grid[2][side_idx], wing_corner_v]
        f = mb._make_face(vs_tri, tuple((abs(v.co.x), v.co.z) for v in vs_tri), midx, smooth=False)
        if f:
            f.normal_update()
            if f.normal.y > 0.0:
                f.normal_flip()
            cap_faces.append(f)
        # Thin step from wing_corner_v to v_bot_out (4 mm)
        # Connect front floor thin slab rim on -Y and sides so floor rests cleanly on z = 0.0
        mb._register_island("mat_plaster", FULL_UV, cap_faces)

    # Front floor edge skirt at y = y_front (4 mm high, z = 0.0 .. floor_t) so floor grounds flush at z = 0
    front_ring_top = [fl_front_out] + floor_front_row + [fr_front_out]
    front_ring_bot = [mb.bm.verts.new(Vector((v.co.x, v.co.y, 0.0))) for v in front_ring_top]
    skirt_faces = []
    for k in range(len(front_ring_top) - 1):
        vs = [front_ring_bot[k], front_ring_bot[k + 1], front_ring_top[k + 1], front_ring_top[k]]
        f = mb._make_face(vs, ((0, 0), (0.25, 0), (0.25, floor_t), (0, floor_t)), midx, smooth=False)
        if f:
            f.normal_update()
            if f.normal.y > 0.0:
                f.normal_flip()
            skirt_faces.append(f)
    # Left and right front-apron side skirts (y_wing_end .. y_front)
    for v_top_back, v_top_fr, v_bot_back, v_bot_fr, nx_exp in (
        (fl_wing_out, fl_front_out, outer_bot[0], front_ring_bot[0], -1.0),
        (fr_wing_out, fr_front_out, outer_bot[-1], front_ring_bot[-1], +1.0),
    ):
        vs = [v_bot_back, v_bot_fr, v_top_fr, v_top_back]
        f = mb._make_face(vs, ((0, 0), (2.2, 0), (2.2, floor_t), (0, floor_t)), midx, smooth=False)
        if f:
            f.normal_update()
            if f.normal.x * nx_exp < 0.0:
                f.normal_flip()
            skirt_faces.append(f)
    mb._register_island("mat_plaster", FULL_UV, skirt_faces)

    return mb.finalize(mats, smooth_angle_deg=42.0)


def build_ip_stand_light(mats):
    """3. ip_stand_light: Standalone adjustable 3-section light stand (~1.96 m tall)."""
    mb = MeshBuilder("ip_stand_light")
    add_light_stand(mb, height=1.86, base_radius=0.43, add_baby_pin=True)
    return mb.finalize(mats, smooth_angle_deg=42.0)


def build_ip_softbox_rect(mats):
    """4. ip_softbox_rect: 0.60 x 0.90 m rectangular portrait softbox on light stand."""
    mb = MeshBuilder("ip_softbox_rect")
    stand_h = 1.92
    pitch_deg = 14.0
    add_light_stand(mb, height=stand_h, base_radius=0.45)

    hm = head_matrix(Vector((0.0, 0.0, stand_h + 0.08)), pitch_deg)
    add_strobe_head(mb, hm, stand_top_z=stand_h)
    emit_c, emit_d = add_rect_softbox_head(mb, hm, width=0.60, height=0.90, depth=0.44)

    anchor = {
        "position": [round(emit_c.x, 4), round(emit_c.y, 4), round(emit_c.z, 4)],
        "direction": [round(emit_d.x, 5), round(emit_d.y, 5), round(emit_d.z, 5)],
        "emitter_shape": "rect",
        "emitter_size_m": [0.58, 0.88],
        "beam_angle_deg": 95.0,
    }
    return mb.finalize(mats, smooth_angle_deg=42.0, light_anchor=anchor)


def build_ip_softbox_octa(mats):
    """
    5. ip_softbox_octa: 1.20 m deep parabolic octabox on a heavy boom arm stand
    with rear counterweight. Floor footprint (stand tripod) centered at (0, 0, 0).
    """
    mb = MeshBuilder("ip_softbox_octa")
    stand_h = 2.15
    add_light_stand(mb, height=stand_h, base_radius=0.52, heavy=True)

    # Heavy cast boom pivot knuckle on top of stand
    knuckle = Vector((0.0, 0.0, stand_h + 0.03))
    mb.add_cylinder(0.038, 0.085, segments=14,
                    matrix=Matrix.Translation((0.0, 0.0, stand_h - 0.01)),
                    mat="mat_metal_black")
    mb.add_cylinder(0.032, 0.095, segments=14,
                    matrix=Matrix.Translation((knuckle.x - 0.047, knuckle.y, knuckle.z))
                    @ Matrix.Rotation(math.pi * 0.5, 4, 'Y'),
                    mat="mat_metal_black")
    # Big chrome clamping ratchet lever
    mb.add_strut((0.048, 0.0, knuckle.z), (0.095, 0.03, knuckle.z - 0.09),
                 0.008, 0.011, segments=8, mat="mat_metal_chrome")

    # Boom arm pitched upward +15 deg toward -Y
    boom_pitch = math.radians(15.0)
    boom_dir = Vector((0.0, -math.cos(boom_pitch), math.sin(boom_pitch)))
    p_rear = knuckle - boom_dir * 0.88
    p_tip = knuckle + boom_dir * 1.12
    mb.add_strut(p_rear, p_tip, 0.017, 0.015, segments=12, mat="mat_metal_black")

    # Dual cast counterweight discs + rubber bumper at rear end
    cw_m = matrix_from_pos_fwd(p_rear + boom_dir * 0.06, boom_dir)
    mb.add_cylinder(0.068, 0.055, segments=16, matrix=cw_m, mat="mat_metal_black")
    mb.add_cylinder(0.068, 0.055, segments=16, matrix=cw_m, z0=0.065, mat="mat_metal_black")
    mb.add_cylinder(0.024, 0.040, segments=12, matrix=cw_m, z0=-0.055, mat="mat_rubber_black")

    # Front swivel head + monolight + 1.20 m octagonal softbox pitched -24 deg downward
    pitch_deg = 24.0
    head_origin = p_tip + Vector((0.0, -0.02, -0.08))
    mb.add_strut(p_tip, head_origin + Vector((0.0, 0.0, 0.04)), 0.016, 0.016,
                 segments=10, mat="mat_metal_black")
    hm = head_matrix(head_origin, pitch_deg)
    add_strobe_head(mb, hm, stand_top_z=None)

    # 8-sided deep parabolic octabox shell (radius = 0.60 m => 1.20 m diameter!)
    z_start = 0.11
    depth = 0.46
    recess = 0.042
    z_end = z_start + depth
    z_diff = z_end - recess
    r_max = 0.60

    octa_specs = [
        (z_start, 0.075),
        (z_start + depth * 0.28, r_max * 0.56),
        (z_start + depth * 0.65, r_max * 0.90),
        (z_end, r_max),
    ]

    def octa_ring(z_val, rad):
        pts = []
        for k in range(8):
            ang = math.radians(22.5 + k * 45.0)
            pts.append(hm @ Vector((rad * math.cos(ang), rad * math.sin(ang), z_val)))
        return pts

    outer_rings = [octa_ring(z, r) for z, r in octa_specs]
    mb.add_loft_rings(outer_rings, mat="mat_fabric_black", smooth=False, closed_u=True)

    # Front spill lip + recessed diffuser collar
    front_inner = octa_ring(z_end, r_max - 0.014)
    recess_inner = octa_ring(z_diff, r_max - 0.016)
    mb.add_loft_rings([outer_rings[-1], front_inner, recess_inner],
                      mat="mat_fabric_black", smooth=False, closed_u=True)

    # Octagonal diffuser emitting disc (8 triangles, zero n-gons, proportional world UVs)
    mb.add_disc(r_max - 0.015, segments=8,
                matrix=hm @ Matrix.Rotation(math.radians(22.5), 4, 'Z'),
                mat="mat_diffuser", atlas=FULL_UV, z=z_diff, normal_sign=1, fit_full=False)

    emit_c = hm @ Vector((0.0, 0.0, z_diff))
    emit_d = (hm.to_3x3() @ Vector((0.0, 0.0, 1.0))).normalized()
    anchor = {
        "position": [round(emit_c.x, 4), round(emit_c.y, 4), round(emit_c.z, 4)],
        "direction": [round(emit_d.x, 5), round(emit_d.y, 5), round(emit_d.z, 5)],
        "emitter_shape": "octa",
        "emitter_size_m": [1.18, 1.18],
        "beam_angle_deg": 105.0,
    }
    return mb.finalize(mats, smooth_angle_deg=42.0, light_anchor=anchor)


def build_ip_stripbox(mats):
    """6. ip_stripbox: 0.30 x 1.40 m tall narrow rim/kicker stripbox on light stand."""
    mb = MeshBuilder("ip_stripbox")
    stand_h = 1.66
    pitch_deg = 10.0
    add_light_stand(mb, height=stand_h, base_radius=0.43)

    hm = head_matrix(Vector((0.0, 0.0, stand_h + 0.08)), pitch_deg)
    add_strobe_head(mb, hm, stand_top_z=stand_h)
    emit_c, emit_d = add_rect_softbox_head(mb, hm, width=0.30, height=1.40, depth=0.36)

    # Subtle 5-blade horizontal black egg-crate spill louvers in the recessed lip
    z_louver = 0.11 + 0.36 - 0.020
    for k in range(-2, 3):
        mb.add_box((0.276, 0.004, 0.036), matrix=hm, center=(0.0, k * 0.25, z_louver),
                   mat="mat_fabric_black")

    anchor = {
        "position": [round(emit_c.x, 4), round(emit_c.y, 4), round(emit_c.z, 4)],
        "direction": [round(emit_d.x, 5), round(emit_d.y, 5), round(emit_d.z, 5)],
        "emitter_shape": "rect",
        "emitter_size_m": [0.28, 1.38],
        "beam_angle_deg": 70.0,
    }
    return mb.finalize(mats, smooth_angle_deg=42.0, light_anchor=anchor)


def build_ip_beauty_dish(mats):
    """
    7. ip_beauty_dish: 0.56 m (22 in) parabolic beauty dish with center deflector disc
    on chrome standoffs and removable front honeycomb/louver grid, on light stand.
    """
    mb = MeshBuilder("ip_beauty_dish")
    stand_h = 1.90
    pitch_deg = 18.0
    add_light_stand(mb, height=stand_h, base_radius=0.44)

    hm = head_matrix(Vector((0.0, 0.0, stand_h + 0.08)), pitch_deg)
    add_strobe_head(mb, hm, stand_top_z=stand_h)

    z0 = 0.11
    depth = 0.19
    r_max = 0.28
    segs = 24

    # Parabolic dish profile (r, z)
    outer_prof = []
    inner_prof = []
    for k in range(6):
        t = k / 5.0
        r = 0.075 + (r_max - 0.075) * (t ** 0.72)
        z = z0 + depth * (t ** 1.25)
        outer_prof.append((r + 0.005, z))
        inner_prof.append((r, z + 0.002))

    # Matte black spun metal outer shell
    mb.add_lathe(outer_prof, segments=segs, matrix=hm, mat="mat_metal_black",
                 smooth=True, flip_normals=False)
    # Bright emissive inner bounce dish surface (mat_diffuser)
    mb.add_lathe(inner_prof, segments=segs, matrix=hm, mat="mat_diffuser",
                 smooth=True, flip_normals=True)
    # Front rolled lip connecting outer & inner rim
    rim_ring_out = [hm @ Vector(((r_max + 0.005) * math.cos(2 * math.pi * i / segs),
                                 (r_max + 0.005) * math.sin(2 * math.pi * i / segs),
                                 z0 + depth)) for i in range(segs)]
    rim_ring_in = [hm @ Vector((r_max * math.cos(2 * math.pi * i / segs),
                                r_max * math.sin(2 * math.pi * i / segs),
                                z0 + depth + 0.002)) for i in range(segs)]
    mb.add_loft_rings([rim_ring_out, rim_ring_in], mat="mat_metal_black", smooth=False, closed_u=True)

    # Emitting rear bulb bounce disc behind deflector
    mb.add_disc(0.076, segments=16, matrix=hm, mat="mat_diffuser",
                z=z0 + 0.006, normal_sign=1, fit_full=False)

    # Iconic center deflector cap suspended on 3 chrome standoff posts
    z_defl = z0 + 0.085
    mb.add_cylinder(0.068, 0.012, segments=18, matrix=hm, z0=z_defl,
                    mat="mat_metal_black", cap0_mat="mat_metal_chrome")
    for k in range(3):
        ang = math.radians(30.0 + k * 120.0)
        p_a = hm @ Vector((0.052 * math.cos(ang), 0.052 * math.sin(ang), z0 + 0.005))
        p_b = hm @ Vector((0.052 * math.cos(ang), 0.052 * math.sin(ang), z_defl + 0.002))
        mb.add_strut(p_a, p_b, 0.0035, 0.0035, segments=6, mat="mat_metal_chrome")

    # Crisp front grid collar + cross-blade louver grid (light clearly visible between blades)
    z_grid = z0 + depth + 0.002
    grid_d = 0.028
    # Outer black grid bezel ring
    mb.add_cylinder(r_max + 0.008, grid_d, segments=segs, matrix=hm, z0=z_grid,
                    mat="mat_metal_black", cap0=False, cap1=False)
    # 5 horizontal + 5 vertical thin blades clipped cleanly to circle radius
    for offset in (-0.18, -0.09, 0.0, 0.09, 0.18):
        chord = 2.0 * math.sqrt(max(0.001, (r_max - 0.004) ** 2 - offset ** 2))
        mb.add_box((chord, 0.003, grid_d), matrix=hm,
                   center=(0.0, offset, z_grid + grid_d * 0.5), mat="mat_metal_black")
        mb.add_box((0.003, chord, grid_d), matrix=hm,
                   center=(offset, 0.0, z_grid + grid_d * 0.5), mat="mat_metal_black")

    emit_c = hm @ Vector((0.0, 0.0, z_grid + grid_d * 0.5))
    emit_d = (hm.to_3x3() @ Vector((0.0, 0.0, 1.0))).normalized()
    anchor = {
        "position": [round(emit_c.x, 4), round(emit_c.y, 4), round(emit_c.z, 4)],
        "direction": [round(emit_d.x, 5), round(emit_d.y, 5), round(emit_d.z, 5)],
        "emitter_shape": "disc",
        "emitter_size_m": [0.56, 0.56],
        "beam_angle_deg": 55.0,
    }
    return mb.finalize(mats, smooth_angle_deg=42.0, light_anchor=anchor)


def build_ip_fresnel(mats):
    """
    8. ip_fresnel: Cinema ribbed Fresnel spotlight with stepped concentric Fresnel lens
    and 4-leaf hinged barn doors on a classic staggered-leg C-stand base.
    """
    mb = MeshBuilder("ip_fresnel")
    stand_h = 1.88
    pitch_deg = 17.0
    add_c_stand(mb, height=stand_h, base_radius=0.44)

    # U-yoke rising from top of C-stand to lamp pivot
    pivot_z = stand_h + 0.16
    mb.add_cylinder(0.018, 0.045, segments=12,
                    matrix=Matrix.Translation((0.0, 0.0, stand_h - 0.01)),
                    mat="mat_metal_black")
    mb.add_box((0.265, 0.026, 0.016), center=(0.0, 0.0, stand_h + 0.036),
               mat="mat_metal_black")
    for sx in (-0.125, +0.125):
        mb.add_box((0.016, 0.026, 0.145), center=(sx, 0.0, stand_h + 0.108),
                   mat="mat_metal_black")
        mb.add_cylinder(0.018, 0.024, segments=12,
                        matrix=Matrix.Translation((sx + (0.012 if sx > 0 else -0.036), 0.0, pivot_z))
                        @ Matrix.Rotation(math.pi * 0.5, 4, 'Y'),
                        mat="mat_metal_chrome")

    hm = head_matrix(Vector((0.0, 0.0, pivot_z)), pitch_deg)

    # Ribbed cylindrical cinema Fresnel housing (local z = -0.17 .. +0.14)
    mb.add_cylinder(0.105, 0.31, segments=18, matrix=hm, z0=-0.17, mat="mat_metal_black")
    # Cooling fin ribs around housing
    for zr in (-0.13, -0.08, -0.03, 0.02, 0.07):
        mb.add_cylinder(0.114, 0.014, segments=18, matrix=hm, z0=zr, mat="mat_metal_black")
    # Rear spot/flood focus knob & bail handle
    mb.add_cylinder(0.024, 0.032, segments=12, matrix=hm, z0=-0.202, mat="mat_metal_chrome")
    mb.add_box((0.12, 0.016, 0.016), matrix=hm, center=(0.0, 0.065, -0.205), mat="mat_metal_black")

    # Front bezel frame + stepped concentric Fresnel lens (mat_diffuser)
    z_lens = 0.142
    mb.add_cylinder(0.116, 0.032, segments=18, matrix=hm, z0=0.125,
                    mat="mat_metal_black", cap0=False, cap1=False)
    # 3 concentric stepped Fresnel glass lens rings + center dome
    mb.add_disc(0.095, segments=20, matrix=hm, mat="mat_diffuser",
                z=z_lens, normal_sign=1, fit_full=False)
    for r_step, dz_step in ((0.072, 0.005), (0.048, 0.010), (0.024, 0.014)):
        mb.add_cylinder(r_step, 0.005, segments=20, matrix=hm, z0=z_lens + dz_step - 0.005,
                        mat="mat_diffuser", cap0=False, cap1=True, cap1_fit_full=False)

    # Open 4-bar front accessory bezel frame (leaves center 0.208 x 0.208 m open for Fresnel lens)
    z_bezel = 0.156
    bar_t = 0.015
    frame_half = 0.112
    frame_span = (frame_half + bar_t * 0.5) * 2.0
    mb.add_box((frame_span, bar_t, 0.014), matrix=hm, center=(0.0, +frame_half, z_bezel),
               mat="mat_metal_black")
    mb.add_box((frame_span, bar_t, 0.014), matrix=hm, center=(0.0, -frame_half, z_bezel),
               mat="mat_metal_black")
    mb.add_box((bar_t, frame_span - 2.0 * bar_t, 0.014), matrix=hm, center=(+frame_half, 0.0, z_bezel),
               mat="mat_metal_black")
    mb.add_box((bar_t, frame_span - 2.0 * bar_t, 0.014), matrix=hm, center=(-frame_half, 0.0, z_bezel),
               mat="mat_metal_black")

    # 4 hinged barn doors flared outward at 36 degrees around the Fresnel lens
    door_len = 0.145
    door_w = 0.220
    door_t = 0.004
    flare = math.radians(36.0)
    # Top (+Y), Bottom (-Y), Right (+X), Left (-X)
    door_specs = [
        ((0.0, +frame_half, z_bezel + 0.006), Matrix.Rotation(-flare, 4, 'X'), (door_w, door_t, door_len), (0.0, 0.0, door_len * 0.5)),
        ((0.0, -frame_half, z_bezel + 0.006), Matrix.Rotation(+flare, 4, 'X'), (door_w, door_t, door_len), (0.0, 0.0, door_len * 0.5)),
        ((+frame_half, 0.0, z_bezel + 0.006), Matrix.Rotation(+flare, 4, 'Y'), (door_t, door_w, door_len), (0.0, 0.0, door_len * 0.5)),
        ((-frame_half, 0.0, z_bezel + 0.006), Matrix.Rotation(-flare, 4, 'Y'), (door_t, door_w, door_len), (0.0, 0.0, door_len * 0.5)),
    ]
    for hinge_pt, rot_m, d_size, d_ctr in door_specs:
        dm = hm @ Matrix.Translation(hinge_pt) @ rot_m
        mb.add_box(d_size, matrix=dm, center=d_ctr, mat="mat_metal_black")

    emit_c = hm @ Vector((0.0, 0.0, z_lens + 0.012))
    emit_d = (hm.to_3x3() @ Vector((0.0, 0.0, 1.0))).normalized()
    anchor = {
        "position": [round(emit_c.x, 4), round(emit_c.y, 4), round(emit_c.z, 4)],
        "direction": [round(emit_d.x, 5), round(emit_d.y, 5), round(emit_d.z, 5)],
        "emitter_shape": "disc",
        "emitter_size_m": [0.19, 0.19],
        "beam_angle_deg": 35.0,
    }
    return mb.finalize(mats, smooth_angle_deg=42.0, light_anchor=anchor)


def build_ip_vflat(mats):
    """
    9. ip_vflat: Two hinged 1.20 x 2.40 m studio foamcore boards in a self-supporting
    105-degree V. At yaw=0 the open V faces -Y with WHITE foam inside (-Y) and BLACK
    foam outside (+Y); rotate 180 deg for negative fill.
    """
    mb = MeshBuilder("ip_vflat")
    panel_w = 1.20
    panel_h = 2.40
    panel_t = 0.024
    wing_angle = math.radians(37.5)  # 180 - 2*37.5 = 105 deg included V angle
    ca, sa = math.cos(wing_angle), math.sin(wing_angle)

    # Center Y footprint cleanly around y = 0
    y_hinge = 0.5 * panel_w * sa
    gap = 0.006

    # Left wing: extends from hinge toward (-X, -Y); local -Y (face 2) faces inward (-Y)
    left_ctr = Vector((-gap - 0.5 * panel_w * ca, y_hinge - 0.5 * panel_w * sa, panel_h * 0.5))
    m_left = Matrix.Translation(left_ctr) @ Matrix.Rotation(+wing_angle, 4, 'Z')
    mb.add_box(
        (panel_w, panel_t, panel_h),
        matrix=m_left,
        mat="mat_foam",
        atlas=FOAM_WHITE,
        face_atlases={2: FOAM_WHITE, 3: FOAM_BLACK, 0: FOAM_BLACK, 1: FOAM_BLACK, 4: FOAM_BLACK, 5: FOAM_BLACK},
    )

    # Right wing: extends from hinge toward (+X, -Y); local -Y (face 2) faces inward (-Y)
    right_ctr = Vector((+gap + 0.5 * panel_w * ca, y_hinge - 0.5 * panel_w * sa, panel_h * 0.5))
    m_right = Matrix.Translation(right_ctr) @ Matrix.Rotation(-wing_angle, 4, 'Z')
    mb.add_box(
        (panel_w, panel_t, panel_h),
        matrix=m_right,
        mat="mat_foam",
        atlas=FOAM_WHITE,
        face_atlases={2: FOAM_WHITE, 3: FOAM_BLACK, 0: FOAM_BLACK, 1: FOAM_BLACK, 4: FOAM_BLACK, 5: FOAM_BLACK},
    )

    # Black gaffer-tape vertical hinge strip along the spine
    mb.add_box((0.028, 0.030, panel_h - 0.004), center=(0.0, y_hinge, panel_h * 0.5),
               mat="mat_fabric_black")

    return mb.finalize(mats, smooth_angle_deg=42.0)


def build_ip_reflector(mats):
    """
    10. ip_reflector: Round 5-in-1 collapsible reflector (~1.10 m diameter) mounted
    on a telescopic reflector holder arm on a light stand. Silver face toward -Y,
    gold face toward +Y, pitched slightly upward (+12 deg) for classic under-chin bounce.
    """
    mb = MeshBuilder("ip_reflector")
    stand_h = 1.24
    add_light_stand(mb, height=stand_h, base_radius=0.40)

    # Swivel holder bracket on top of stand
    mb.add_cylinder(0.022, 0.055, segments=12,
                    matrix=Matrix.Translation((0.0, 0.0, stand_h - 0.01)),
                    mat="mat_metal_black")
    mb.add_box((0.055, 0.045, 0.048), center=(0.0, -0.02, stand_h + 0.03),
               mat="mat_metal_black")

    # Reflector plane tilted upward +12 deg (pitch = -12 deg in head_matrix)
    disc_r = 0.55
    hm = head_matrix(Vector((0.0, -0.05, stand_h + 0.04)), pitch_deg=-12.0)

    # Vertical chrome holder bar behind the disc with top and bottom spring clips
    mb.add_cylinder(0.008, disc_r * 2.16, segments=10,
                    matrix=hm @ Matrix.Translation((0.0, -disc_r * 1.08, -0.022))
                    @ Matrix.Rotation(-math.pi * 0.5, 4, 'X'),
                    mat="mat_metal_chrome")
    for sy in (-disc_r, +disc_r):
        mb.add_box((0.036, 0.034, 0.048), matrix=hm, center=(0.0, sy, -0.004),
                   mat="mat_metal_black")

    # Black zippered spring-steel rim torus around circumference
    rim_segs = 32
    rim_pts = [
        hm @ Vector((disc_r * math.cos(2.0 * math.pi * i / rim_segs),
                     disc_r * math.sin(2.0 * math.pi * i / rim_segs),
                     0.0))
        for i in range(rim_segs)
    ]
    mb.add_tube(rim_pts, radius=0.015, segments=10, mat="mat_fabric_black",
                cap_ends=False, closed_loop=True)

    # Silver front reflective disc (-Y / local +Z) & warm gold back disc (+Y / local -Z)
    mb.add_disc(disc_r - 0.006, segments=rim_segs, matrix=hm,
                mat="mat_accents", atlas=ACC_REFL_SILVER, z=0.004,
                normal_sign=1, fit_full=True)
    mb.add_disc(disc_r - 0.006, segments=rim_segs, matrix=hm,
                mat="mat_accents", atlas=ACC_REFL_GOLD, z=-0.004,
                normal_sign=-1, fit_full=True)

    return mb.finalize(mats, smooth_angle_deg=42.0)


def build_ip_flag(mats):
    """
    11. ip_flag: Matte black 0.60 x 0.90 m duvetyne solid flag on a chrome C-stand
    and gobo grip arm. Flag panel faces -Y to cut light spill.
    """
    mb = MeshBuilder("ip_flag")
    stand_h = 1.66
    add_c_stand(mb, height=stand_h, base_radius=0.43)

    # Primary gobo grip head (disc housing + chrome T-handle) at top of C-stand
    mb.add_cylinder(0.034, 0.048, segments=14,
                    matrix=Matrix.Translation((0.0, -0.024, stand_h + 0.02))
                    @ Matrix.Rotation(-math.pi * 0.5, 4, 'X'),
                    mat="mat_metal_chrome")
    mb.add_strut((0.0, 0.024, stand_h + 0.02), (0.0, 0.085, stand_h + 0.02),
                 0.006, 0.006, segments=8, mat="mat_metal_chrome")
    mb.add_strut((-0.042, 0.085, stand_h + 0.02), (0.042, 0.085, stand_h + 0.02),
                 0.007, 0.007, segments=8, mat="mat_metal_chrome")

    # Extending horizontal chrome gobo arm along +X
    arm_z = stand_h + 0.02
    mb.add_strut((-0.18, -0.02, arm_z), (0.48, -0.02, arm_z),
                 0.008, 0.008, segments=10, mat="mat_metal_chrome")
    # Secondary grip head at arm end gripping the flag's pin
    mb.add_cylinder(0.028, 0.042, segments=12,
                    matrix=Matrix.Translation((0.36, -0.042, arm_z))
                    @ Matrix.Rotation(-math.pi * 0.5, 4, 'X'),
                    mat="mat_metal_black")

    # Steel flag mounting pin + 3-sided steel perimeter wire frame + 0.60 x 0.90 m black cloth
    flag_w = 0.60
    flag_h = 0.90
    flag_x0 = 0.44
    flag_cx = flag_x0 + flag_w * 0.5
    flag_y = -0.045
    mb.add_strut((0.35, flag_y, arm_z), (flag_x0, flag_y, arm_z),
                 0.005, 0.005, segments=8, mat="mat_metal_chrome")
    # Left, top, bottom steel perimeter rods (open right edge is authentic studio flag style)
    mb.add_strut((flag_x0, flag_y, arm_z - flag_h * 0.5),
                 (flag_x0, flag_y, arm_z + flag_h * 0.5),
                 0.005, 0.005, segments=8, mat="mat_metal_chrome")
    mb.add_strut((flag_x0, flag_y, arm_z + flag_h * 0.5),
                 (flag_x0 + flag_w, flag_y, arm_z + flag_h * 0.5),
                 0.005, 0.005, segments=8, mat="mat_metal_chrome")
    mb.add_strut((flag_x0, flag_y, arm_z - flag_h * 0.5),
                 (flag_x0 + flag_w, flag_y, arm_z - flag_h * 0.5),
                 0.005, 0.005, segments=8, mat="mat_metal_chrome")

    # Solid matte-black duvetyne fabric panel (8 mm thick so visible from both sides)
    mb.add_box((flag_w - 0.004, 0.008, flag_h - 0.004),
               center=(flag_cx, flag_y, arm_z), mat="mat_fabric_black")

    return mb.finalize(mats, smooth_angle_deg=42.0)


def _build_apple_box_common(name, height, mats, with_handles=True):
    """Build a standard 20 x 12 in (0.508 x 0.305 m) birch plywood studio apple box."""
    mb = MeshBuilder(name)
    length = 0.508  # 20 in along X
    width = 0.305   # 12 in along Y
    ply = 0.014

    if with_handles:
        # Top & bottom birch plywood lids (with subtle chamfer)
        mb.add_beveled_box((length, width, ply), bevel=0.0025,
                           center=(0.0, 0.0, ply * 0.5), mat="mat_wood")
        mb.add_beveled_box((length, width, ply), bevel=0.0025,
                           center=(0.0, 0.0, height - ply * 0.5), mat="mat_wood")
        inner_h = height - 2.0 * ply
        inner_w = width - 2.0 * ply
        # Long front (-Y) and back (+Y) side walls
        for sy in (-(width - ply) * 0.5, +(width - ply) * 0.5):
            mb.add_box((length, ply, inner_h), center=(0.0, sy, height * 0.5), mat="mat_wood")
        # Authentic internal center reinforcing rib plank
        mb.add_box((ply, inner_w, inner_h), center=(0.0, 0.0, height * 0.5), mat="mat_wood")
        # Both short end panels (+/-X) with real oval hand-hold cutouts
        hole_w = 0.112
        hole_h = min(0.044, inner_h * 0.55)
        for sx in (-(length - ply) * 0.5, +(length - ply) * 0.5):
            m_end = Matrix.Translation((sx, 0.0, height * 0.5)) @ Matrix.Rotation(math.pi * 0.5, 4, 'Z')
            mb.add_panel_with_oval_cutout(inner_w, inner_h, ply, hole_w, hole_h,
                                          matrix=m_end, mat="mat_wood")
    else:
        # Quarter apple (2 in / 0.051 m): solid-frame beveled birch box with recessed edge seam
        mb.add_beveled_box((length, width, 0.016), bevel=0.0025,
                           center=(0.0, 0.0, 0.008), mat="mat_wood")
        mb.add_box((length - 0.008, width - 0.008, height - 0.032),
                   center=(0.0, 0.0, height * 0.5), mat="mat_wood")
        mb.add_beveled_box((length, width, 0.016), bevel=0.0025,
                           center=(0.0, 0.0, height - 0.008), mat="mat_wood")

    return mb.finalize(mats, smooth_angle_deg=42.0)


def build_ip_apple_box_full(mats):
    """12. ip_apple_box_full: Standard 20 x 12 x 8 in (0.508 x 0.305 x 0.203 m) full apple box."""
    return _build_apple_box_common("ip_apple_box_full", 0.203, mats, with_handles=True)


def build_ip_apple_box_half(mats):
    """13. ip_apple_box_half: Standard 20 x 12 x 4 in (0.508 x 0.305 x 0.102 m) half apple box."""
    return _build_apple_box_common("ip_apple_box_half", 0.102, mats, with_handles=True)


def build_ip_apple_box_quarter(mats):
    """14. ip_apple_box_quarter: Standard 20 x 12 x 2 in (0.508 x 0.305 x 0.051 m) quarter apple box."""
    return _build_apple_box_common("ip_apple_box_quarter", 0.051, mats, with_handles=False)


def build_ip_posing_stool(mats):
    """
    15. ip_posing_stool: Adjustable round studio posing stool (0.36 m seat, 0.64 m tall)
    with 5-star base, chrome footrest ring, hydraulic piston, height lever, padded cushion.
    """
    mb = MeshBuilder("ip_posing_stool")

    # 5-star matte-black base hub & arms + rubber floor glides
    mb.add_cylinder(0.038, 0.085, segments=16,
                    matrix=Matrix.Translation((0.0, 0.0, 0.045)), mat="mat_metal_black")
    base_r = 0.26
    for k in range(5):
        ang = math.radians(k * 72.0 - 90.0)
        ca, sa = math.cos(ang), math.sin(ang)
        mb.add_strut((ca * 0.025, sa * 0.025, 0.082),
                     (ca * base_r, sa * base_r, 0.024),
                     0.015, 0.011, segments=10, mat="mat_metal_black")
        mb.add_frustum(0.019, 0.015, 0.024, segments=10,
                       matrix=Matrix.Translation((ca * base_r, sa * base_r, 0.0)),
                       mat="mat_rubber_black")

    # Lower black cylinder & telescoping chrome gas-lift piston
    mb.add_cylinder(0.026, 0.28, segments=16,
                    matrix=Matrix.Translation((0.0, 0.0, 0.075)), mat="mat_metal_black")
    mb.add_cylinder(0.017, 0.22, segments=16,
                    matrix=Matrix.Translation((0.0, 0.0, 0.35)), mat="mat_metal_chrome")

    # Circular chrome footrest ring + 3 radial spokes at z = 0.22 m
    z_foot = 0.22
    r_foot = 0.185
    mb.add_cylinder(0.034, 0.032, segments=14,
                    matrix=Matrix.Translation((0.0, 0.0, z_foot - 0.016)), mat="mat_metal_black")
    ring_segs = 24
    ring_pts = [
        Vector((r_foot * math.cos(2.0 * math.pi * i / ring_segs),
                r_foot * math.sin(2.0 * math.pi * i / ring_segs),
                z_foot))
        for i in range(ring_segs)
    ]
    mb.add_tube(ring_pts, radius=0.008, segments=8, mat="mat_metal_chrome",
                cap_ends=False, closed_loop=True)
    for k in range(3):
        ang = math.radians(k * 120.0 + 30.0)
        mb.add_strut((0.0, 0.0, z_foot),
                     (r_foot * math.cos(ang), r_foot * math.sin(ang), z_foot),
                     0.007, 0.007, segments=8, mat="mat_metal_chrome")

    # Under-seat flange & pneumatic adjust lever
    mb.add_cylinder(0.085, 0.018, segments=16,
                    matrix=Matrix.Translation((0.0, 0.0, 0.555)), mat="mat_metal_black")
    mb.add_strut((0.05, 0.0, 0.558), (0.165, 0.0, 0.535), 0.005, 0.005,
                 segments=8, mat="mat_metal_chrome")
    mb.add_box((0.042, 0.022, 0.012), center=(0.175, 0.0, 0.532), mat="mat_rubber_black")

    # Sculpted round faux-leather seat cushion (0.36 m diameter, top at z = 0.64 m)
    seat_prof = [
        (0.162, 0.570),
        (0.178, 0.580),
        (0.182, 0.605),
        (0.178, 0.628),
        (0.160, 0.638),
        (0.110, 0.641),
    ]
    mb.add_lathe(seat_prof, segments=24, mat="mat_fabric_black",
                 cap_bottom=True, cap_top=True, smooth=True)

    return mb.finalize(mats, smooth_angle_deg=45.0)


def build_ip_posing_cube(mats):
    """16. ip_posing_cube: 0.45 x 0.45 x 0.45 m chamfered birch studio posing cube."""
    mb = MeshBuilder("ip_posing_cube")
    # Subtle recessed shadow plinth at floor so it sits cleanly on paper/concrete
    mb.add_box((0.41, 0.41, 0.012), center=(0.0, 0.0, 0.006), mat="mat_wood")
    mb.add_beveled_box((0.45, 0.45, 0.438), bevel=0.010,
                       center=(0.0, 0.0, 0.012 + 0.438 * 0.5), mat="mat_wood")
    return mb.finalize(mats, smooth_angle_deg=42.0)


def build_ip_posing_bench(mats):
    """17. ip_posing_bench: 1.20 x 0.42 x 0.46 m architectural birch & black steel posing bench."""
    mb = MeshBuilder("ip_posing_bench")
    bench_w = 1.20
    bench_d = 0.42
    bench_h = 0.46
    top_t = 0.044

    # Thick chamfered birch top slab
    mb.add_beveled_box((bench_w, bench_d, top_t), bevel=0.008,
                       center=(0.0, 0.0, bench_h - top_t * 0.5), mat="mat_wood")

    # Under-seat steel longitudinal beam
    z_beam = bench_h - top_t - 0.018
    mb.add_box((0.94, 0.040, 0.036), center=(0.0, 0.0, z_beam), mat="mat_metal_black")

    # Two trapezoid matte-black steel sled leg frames at x = +/- 0.46 m
    z_top_leg = bench_h - top_t
    z_bot_leg = 0.010
    for sx in (-0.46, +0.46):
        # Top mounting plate
        mb.add_box((0.036, 0.34, 0.016), center=(sx, 0.0, z_top_leg - 0.008),
                   mat="mat_metal_black")
        # Front & back slightly splayed square-tube legs
        for sy in (-1.0, +1.0):
            p_top = (sx, sy * 0.145, z_top_leg - 0.012)
            p_bot = (sx, sy * 0.175, z_bot_leg + 0.012)
            mb.add_strut(p_top, p_bot, 0.016, 0.015, segments=8, mat="mat_metal_black")
            # Rubber floor glide pads at z = 0.0
            mb.add_box((0.040, 0.044, 0.010), center=(sx, sy * 0.175, 0.005),
                       mat="mat_rubber_black")
        # Lower horizontal sled runner bar
        mb.add_box((0.032, 0.36, 0.022), center=(sx, 0.0, z_bot_leg + 0.012),
                   mat="mat_metal_black")

    return mb.finalize(mats, smooth_angle_deg=42.0)


def build_ip_camera_tripod(mats):
    """
    18. ip_camera_tripod: Pro mirrorless/DSLR camera + 24-70mm zoom lens with petal hood
    on a fluid-head studio tripod. Lens faces -Y, pan handle points +Y, origin at (0,0,0).
    Target well under 8k tris (~3.8k tris).
    """
    mb = MeshBuilder("ip_camera_tripod")

    # --- Fluid-head tripod ---
    apex_z = 1.15
    spread_r = 0.45
    z_spreader = 0.54

    # Tripod spider apex casting
    mb.add_cylinder(0.052, 0.055, segments=18,
                    matrix=Matrix.Translation((0.0, 0.0, apex_z - 0.025)),
                    mat="mat_metal_black")
    # Center column (vertical) + bottom hook + locking collar
    mb.add_cylinder(0.016, 0.28, segments=14,
                    matrix=Matrix.Translation((0.0, 0.0, 0.96)), mat="mat_metal_black")
    mb.add_cylinder(0.024, 0.032, segments=14,
                    matrix=Matrix.Translation((0.0, 0.0, apex_z + 0.025)), mat="mat_rubber_black")

    # Center mid-level spreader hub
    mb.add_cylinder(0.026, 0.036, segments=12,
                    matrix=Matrix.Translation((0.0, 0.0, z_spreader - 0.018)),
                    mat="mat_metal_black")

    # 3 two-stage splayed tripod legs (one pointing forward -Y, two rear-left/right)
    for k in range(3):
        ang = math.radians(-90.0 + k * 120.0)
        ca, sa = math.cos(ang), math.sin(ang)
        p_apex = Vector((ca * 0.044, sa * 0.044, apex_z))
        p_foot = Vector((ca * spread_r, sa * spread_r, 0.018))
        p_knee = p_apex.lerp(p_foot, 0.52)

        # Leg hinge lug at apex
        mb.add_box((0.032, 0.032, 0.044), center=(p_apex.x, p_apex.y, apex_z),
                   mat="mat_metal_black")
        # Upper leg tube (thicker) & lower leg tube (slimmer)
        mb.add_strut(p_apex, p_knee, 0.015, 0.014, segments=12, mat="mat_metal_black")
        mb.add_strut(p_knee, p_foot, 0.011, 0.010, segments=10, mat="mat_metal_black")
        # Flip-lock clamp housing at knee
        mb.add_strut(p_apex.lerp(p_foot, 0.49), p_apex.lerp(p_foot, 0.55),
                     0.020, 0.018, segments=10, mat="mat_rubber_black")
        # Rubber dome foot resting at z = 0.0
        mb.add_frustum(0.016, 0.012, 0.026, segments=10,
                       matrix=Matrix.Translation((p_foot.x, p_foot.y, 0.0)),
                       mat="mat_rubber_black")
        # Mid-level spreader strut
        p_spr = p_apex.lerp(p_foot, 0.50)
        mb.add_strut((ca * 0.022, sa * 0.022, z_spreader), p_spr,
                     0.007, 0.007, segments=8, mat="mat_metal_black")

    # Fluid video/photo head (z = 1.23 .. 1.295)
    mb.add_cylinder(0.036, 0.030, segments=16,
                    matrix=Matrix.Translation((0.0, 0.0, 1.230)), mat="mat_metal_black")
    mb.add_box((0.072, 0.088, 0.042), center=(0.0, 0.005, 1.272), mat="mat_metal_black")
    # Tilt tension knob on +X side
    mb.add_cylinder(0.022, 0.024, segments=14,
                    matrix=Matrix.Translation((0.036, 0.005, 1.272))
                    @ Matrix.Rotation(math.pi * 0.5, 4, 'Y'),
                    mat="mat_rubber_black")
    # Chrome Arca-Swiss quick-release plate under camera
    mb.add_box((0.068, 0.056, 0.012), center=(0.0, 0.0, 1.298), mat="mat_metal_chrome")

    # Angled rear pan handle extending toward +Y with textured rubber grip
    mb.add_strut((0.022, 0.042, 1.272), (0.030, 0.175, 1.245),
                 0.006, 0.006, segments=8, mat="mat_metal_black")
    mb.add_strut((0.030, 0.175, 1.245), (0.034, 0.295, 1.190),
                 0.012, 0.013, segments=10, mat="mat_rubber_black")

    # --- Pro Mirrorless / DSLR Camera Body (lens toward -Y, right-hand grip on -X) ---
    cam_z = 1.352
    # Main chamfered magnesium body
    mb.add_beveled_box((0.142, 0.062, 0.096), bevel=0.007,
                       center=(0.0, 0.002, cam_z), mat="mat_camera", atlas=CAM_BODY)

    # Sculpted ergonomic right-hand grip on -X side (facing -Y, photographer's right hand is -X!)
    mb.add_beveled_box((0.036, 0.046, 0.092), bevel=0.009,
                       center=(-0.055, -0.028, cam_z - 0.001),
                       mat="mat_camera", atlas=CAM_GRIP)
    # Chrome shutter button & angled front command wheel on grip top
    mb.add_cylinder(0.007, 0.008, segments=12,
                    matrix=Matrix.Translation((-0.055, -0.034, cam_z + 0.044))
                    @ Matrix.Rotation(math.radians(20.0), 4, 'X'),
                    mat="mat_camera", atlas=CAM_METAL)
    mb.add_cylinder(0.009, 0.006, segments=12,
                    matrix=Matrix.Translation((-0.055, -0.048, cam_z + 0.030))
                    @ Matrix.Rotation(math.radians(65.0), 4, 'X'),
                    mat="mat_camera", atlas=CAM_DIAL)

    # Pentaprism / EVF top viewfinder hump
    mb.add_beveled_box((0.058, 0.068, 0.034), bevel=0.006,
                       center=(0.004, 0.004, cam_z + 0.060),
                       mat="mat_camera", atlas=CAM_BODY)
    # Metallic hot-shoe bracket on top of pentaprism
    mb.add_box((0.024, 0.024, 0.005), center=(0.004, 0.004, cam_z + 0.079),
               mat="mat_camera", atlas=CAM_METAL)
    # Rear rubber EVF eyecup (+Y side)
    mb.add_box((0.034, 0.016, 0.024), center=(0.004, 0.042, cam_z + 0.056),
               mat="mat_rubber_black")

    # Top mode dial (+X) & rear command dial (-X)
    mb.add_cylinder(0.014, 0.012, segments=16,
                    matrix=Matrix.Translation((0.048, 0.004, cam_z + 0.046)),
                    mat="mat_camera", atlas=CAM_DIAL)
    mb.add_cylinder(0.011, 0.008, segments=14,
                    matrix=Matrix.Translation((-0.036, 0.014, cam_z + 0.046)),
                    mat="mat_camera", atlas=CAM_DIAL)

    # Recessed rear LCD screen on +Y back face (fit_full on CAM_LCD tile!)
    mb.add_box((0.082, 0.005, 0.056), center=(0.014, 0.034, cam_z - 0.008),
               mat="mat_camera", atlas=CAM_BODY,
               face_atlases={3: CAM_LCD}, fit_full_faces={3})

    # --- Pro 24-70mm f/2.8 Tele-Zoom Lens protruding along -Y ---
    lens_m = head_matrix(Vector((0.006, -0.029, cam_z - 0.003)), pitch_deg=0.0)
    # Chrome lens mount bayonet flange
    mb.add_cylinder(0.038, 0.010, segments=22, matrix=lens_m, z0=0.000,
                    mat="mat_camera", atlas=CAM_METAL)
    # Rear lens barrel
    mb.add_frustum(0.038, 0.043, 0.024, segments=22, matrix=lens_m, z0=0.010,
                   mat="mat_camera", atlas=CAM_BODY)
    # Wide ribbed rubber zoom ring
    mb.add_cylinder(0.045, 0.042, segments=24, matrix=lens_m, z0=0.034,
                    mat="mat_camera", atlas=CAM_RIB)
    # Mid barrel collar
    mb.add_cylinder(0.043, 0.016, segments=22, matrix=lens_m, z0=0.076,
                    mat="mat_camera", atlas=CAM_BODY)
    # Ribbed rubber manual focus ring
    mb.add_cylinder(0.0445, 0.022, segments=24, matrix=lens_m, z0=0.092,
                    mat="mat_camera", atlas=CAM_RIB)
    # Front barrel & iconic crimson-red pro lens ring
    mb.add_cylinder(0.043, 0.018, segments=22, matrix=lens_m, z0=0.114,
                    mat="mat_camera", atlas=CAM_BODY)
    mb.add_cylinder(0.0438, 0.005, segments=22, matrix=lens_m, z0=0.125,
                    mat="mat_camera", atlas=CAM_RED)
    # Recessed front filter bezel
    mb.add_cylinder(0.042, 0.014, segments=22, matrix=lens_m, z0=0.132,
                    mat="mat_camera", atlas=CAM_BODY, cap0=False, cap1=False)
    # Optical coated front glass element (CAM_GLASS, fit_full for radial violet-teal coating!)
    mb.add_disc(0.039, segments=22, matrix=lens_m, mat="mat_camera",
                atlas=CAM_GLASS, z=0.138, normal_sign=1, fit_full=True)

    # Sculpted 4-petal bayonet lens hood (z = 0.140 .. 0.195, double-sided for backface culling)
    hood_segs = 24
    r_h0, r_h1 = 0.043, 0.049
    h_thick = 0.003
    ring_base_o, ring_tip_o, ring_tip_i, ring_base_i = [], [], [], []
    for i in range(hood_segs):
        ang = 2.0 * math.pi * i / hood_segs
        ca, sa = math.cos(ang), math.sin(ang)
        # Longer top/bottom petals (along local Y), shorter side petals (along local X)
        petal_len = 0.034 + 0.024 * (0.5 - 0.5 * math.cos(2.0 * ang))
        z_tip = 0.140 + petal_len
        ring_base_o.append(lens_m @ Vector((r_h0 * ca, r_h0 * sa, 0.140)))
        ring_tip_o.append(lens_m @ Vector((r_h1 * ca, r_h1 * sa, z_tip)))
        ring_tip_i.append(lens_m @ Vector(((r_h1 - h_thick) * ca, (r_h1 - h_thick) * sa, z_tip)))
        ring_base_i.append(lens_m @ Vector(((r_h0 - h_thick) * ca, (r_h0 - h_thick) * sa, 0.140)))
    mb.add_loft_rings([ring_base_o, ring_tip_o, ring_tip_i, ring_base_i],
                      mat="mat_camera", atlas=CAM_BODY, smooth=True, closed_u=True)

    return mb.finalize(mats, smooth_angle_deg=42.0)


def build_ip_backdrop_rack(mats):
    """
    19. ip_backdrop_rack: Wall-leaning matte-black steel backdrop storage rack holding
    3 tall extra seamless paper rolls (chroma green, slate blue, terracotta) leaning
    gently backward (+Y) toward a wall.
    """
    mb = MeshBuilder("ip_backdrop_rack")

    rack_w = 0.72
    rack_d = 0.36
    rack_h = 1.24
    hx, hy = rack_w * 0.5, rack_d * 0.5

    # Bottom rectangular base frame + 4 rubber feet grounded at z = 0.0
    z_base = 0.028
    for sx in (-hx + 0.02, +hx - 0.02):
        for sy in (-hy + 0.02, +hy - 0.02):
            mb.add_cylinder(0.016, 0.018, segments=10,
                            matrix=Matrix.Translation((sx, sy, 0.0)), mat="mat_rubber_black")
    mb.add_box((rack_w, 0.024, 0.024), center=(0.0, -hy + 0.02, z_base), mat="mat_metal_black")
    mb.add_box((rack_w, 0.024, 0.024), center=(0.0, +hy - 0.02, z_base), mat="mat_metal_black")
    mb.add_box((0.024, rack_d, 0.024), center=(-hx + 0.02, 0.0, z_base), mat="mat_metal_black")
    mb.add_box((0.024, rack_d, 0.024), center=(+hx - 0.02, 0.0, z_base), mat="mat_metal_black")

    # Side vertical uprights (rear slightly taller to rest against wall) + upper crossbar & dividers
    for sx in (-hx + 0.02, +hx - 0.02):
        mb.add_box((0.024, 0.024, rack_h), center=(sx, +hy - 0.02, z_base + rack_h * 0.5),
                   mat="mat_metal_black")
        mb.add_strut((sx, -hy + 0.02, z_base), (sx, -hy + 0.04, rack_h * 0.85),
                     0.011, 0.011, segments=8, mat="mat_metal_black")
        mb.add_strut((sx, -hy + 0.04, rack_h * 0.85), (sx, +hy - 0.02, rack_h),
                     0.011, 0.011, segments=8, mat="mat_metal_black")

    # Upper front & back retainer bars + 2 interior slot dividers
    mb.add_box((rack_w, 0.020, 0.020), center=(0.0, -hy + 0.04, rack_h * 0.85),
               mat="mat_metal_black")
    mb.add_box((rack_w, 0.020, 0.020), center=(0.0, +hy - 0.02, rack_h),
               mat="mat_metal_black")
    for dx in (-0.115, +0.115):
        mb.add_box((0.014, rack_d - 0.06, 0.016), center=(dx, 0.0, rack_h * 0.85),
                   mat="mat_metal_black")

    # 3 tall seamless paper rolls (2.75 m tall) leaning 4 deg backward into the rack
    roll_specs = [
        (-0.225, ACC_ROLL_GREEN),
        (0.000, ACC_ROLL_BLUE),
        (+0.225, ACC_ROLL_TERRA),
    ]
    lean = math.radians(-4.0)  # lean top toward +Y (rotation around X by -4 deg moves +Z to +Y!)
    for rx, r_atlas in roll_specs:
        rm = Matrix.Translation((rx, -0.02, 0.025)) @ Matrix.Rotation(lean, 4, 'X')
        # Outer wound paper cylinder (2.72 m tall)
        mb.add_cylinder(0.052, 2.72, segments=16, matrix=rm,
                        mat="mat_accents", atlas=r_atlas)
        # Protruding cardboard inner core ends (birch/kraft color)
        mb.add_cylinder(0.028, 2.78, segments=12, matrix=rm, z0=-0.020, mat="mat_wood")
        # Thin black retaining strap bands around paper roll
        for zb in (0.55, 1.85):
            mb.add_cylinder(0.054, 0.018, segments=16, matrix=rm, z0=zb, mat="mat_rubber_black")

    return mb.finalize(mats, smooth_angle_deg=42.0)


def build_ip_sandbag(mats):
    """
    20. ip_sandbag: Classic dual-pouch studio saddlebag counterweight (0.46 x 0.24 x 0.11 m)
    designed to drape cleanly over a light stand leg.
    """
    mb = MeshBuilder("ip_sandbag")

    # Two plump chamfered black nylon saddle pouches resting flat at z = 0.0
    for sx in (-0.125, +0.125):
        mb.add_beveled_box((0.185, 0.230, 0.095), bevel=0.024,
                           center=(sx, 0.0, 0.0475), mat="mat_fabric_black")
        # Stitched seam collar flap on outer edge
        mb.add_box((0.018, 0.215, 0.014), center=(sx + (0.095 if sx > 0 else -0.095), 0.0, 0.045),
                   mat="mat_rubber_black")

    # Central arched saddle bridge straddling horizontal stand spreader / C-stand low leg
    # Underside sits at z = 0.055 m (clears both 0.049 m light-stand strut and 0.053 m C-stand leg!)
    mb.add_beveled_box((0.110, 0.215, 0.020), bevel=0.005,
                       center=(0.0, 0.0, 0.065), mat="mat_fabric_black")

    # Top webbing carry-handle loop
    handle_pts = [
        Vector((-0.055, 0.0, 0.075)),
        Vector((-0.040, 0.0, 0.112)),
        Vector((0.000, 0.0, 0.120)),
        Vector((0.040, 0.0, 0.112)),
        Vector((0.055, 0.0, 0.075)),
    ]
    mb.add_tube(handle_pts, radius=0.008, segments=8, mat="mat_rubber_black")

    # Small yellow studio weight-rating accent label on top of right pouch
    mb.add_box((0.048, 0.028, 0.004), center=(0.125, -0.065, 0.096),
               mat="mat_accents", atlas=ACC_TAPE_YELLOW)

    return mb.finalize(mats, smooth_angle_deg=45.0)


def build_ip_cable_floor(mats):
    """
    21. ip_cable_floor: Snaking studio power cable resting on the floor (~2.6 m run)
    with a relaxed slack coil loop (smoothly clearing its single self-crossing) and
    molded rubber plug boots at both ends. Footprint centered at (0, 0, 0).
    """
    mb = MeshBuilder("ip_cable_floor")
    r_cab = 0.0075

    # Build smooth studio cable path with a gentle slack coil near center
    raw_pts = []
    # Entry run from stand side (-0.85, -0.40) into coil entry (-0.18, -0.18)
    for k in range(10):
        t = k / 9.0
        x = -0.85 + 0.67 * t
        y = -0.40 + 0.22 * t + 0.09 * math.sin(math.pi * t)
        raw_pts.append((x, y, r_cab))

    # Relaxed 360-deg studio slack coil loop (radius ~0.19 m centered at (-0.02, -0.02))
    # Lifts smoothly to z = r_cab + 0.016 near the end of the loop where it crosses over itself
    coil_n = 20
    for k in range(1, coil_n + 1):
        t = k / float(coil_n)
        ang = -math.pi * 0.72 + 2.0 * math.pi * t
        rad = 0.19 + 0.015 * math.sin(2.0 * ang)
        x = -0.02 + rad * math.cos(ang)
        y = -0.02 + rad * math.sin(ang)
        # Smooth bump over crossing near t in [0.78, 1.0]
        lift = 0.0
        if t > 0.75:
            u = (t - 0.75) / 0.25
            lift = 0.016 * math.sin(math.pi * u)
        raw_pts.append((x, y, r_cab + lift))

    # Exit run snaking cleanly out to wall side (+0.92, +0.42)
    last_x, last_y, _ = raw_pts[-1]
    for k in range(1, 13):
        t = k / 12.0
        x = last_x + (0.92 - last_x) * t
        y = last_y + (0.42 - last_y) * t - 0.12 * math.sin(math.pi * t)
        raw_pts.append((x, y, r_cab))

    # Center XY footprint around (0, 0)
    min_x = min(p[0] for p in raw_pts)
    max_x = max(p[0] for p in raw_pts)
    min_y = min(p[1] for p in raw_pts)
    max_y = max(p[1] for p in raw_pts)
    ox = 0.5 * (min_x + max_x)
    oy = 0.5 * (min_y + max_y)
    pts = [Vector((x - ox, y - oy, z)) for x, y, z in raw_pts]

    mb.add_tube(pts, radius=r_cab, segments=10, mat="mat_rubber_black", cap_ends=True)

    # Molded IEC / wall connector boots at both ends
    for p_end, p_adj in ((pts[0], pts[1]), (pts[-1], pts[-2])):
        fwd = (p_end - p_adj).normalized()
        bm_m = matrix_from_pos_fwd(p_end, fwd)
        mb.add_frustum(0.011, 0.013, 0.048, segments=10, matrix=bm_m, mat="mat_rubber_black")
        mb.add_cylinder(0.005, 0.014, segments=8, matrix=bm_m, z0=0.048, mat="mat_metal_chrome")

    return mb.finalize(mats, smooth_angle_deg=48.0)


def build_ip_gaffer_mark(mats):
    """
    22. ip_gaffer_mark: Photographer's yellow gaffer-tape 'X' mark at the subject spot.
    Spans z = 0.000 .. 0.0032 m so it grounds flush at z = 0 AND sits 2 mm proud above
    the 0.0012 m sweep/cyc paper floor without z-fighting.
    """
    mb = MeshBuilder("ip_gaffer_mark")
    strip_len = 0.28
    strip_w = 0.048

    # Lower diagonal tape strip (z = 0.000 .. 0.0024)
    m1 = Matrix.Translation((0.0, 0.0, 0.0012)) @ Matrix.Rotation(math.radians(45.0), 4, 'Z')
    mb.add_beveled_box((strip_len, strip_w, 0.0024), bevel=0.0006,
                       matrix=m1, mat="mat_accents", atlas=ACC_TAPE_YELLOW)

    # Upper overlapping diagonal tape strip (z = 0.0008 .. 0.0032)
    m2 = Matrix.Translation((0.0, 0.0, 0.0020)) @ Matrix.Rotation(math.radians(-45.0), 4, 'Z')
    mb.add_beveled_box((strip_len, strip_w, 0.0024), bevel=0.0006,
                       matrix=m2, mat="mat_accents", atlas=ACC_TAPE_YELLOW)

    return mb.finalize(mats, smooth_angle_deg=42.0)


# -----------------------------------------------------------------------------
# Split Room Shell Pieces (all vertices within <= 4.0 m per axis of piece origin)
# -----------------------------------------------------------------------------

def build_ip_room_floor(mats):
    """
    23. ip_room_floor: Modular 4.80 x 4.60 m polished concrete studio floor tile
    (x in [-2.4, +2.4], y in [-2.3, +2.3], z = 0.0). Tiled 2x2 in Full Studio for
    a 9.60 x 9.20 m floor while keeping every vertex well within 4 m of its origin.
    """
    mb = MeshBuilder("ip_room_floor")
    w, d = 4.80, 4.60
    hw, hd = w * 0.5, d * 0.5
    nx, ny = 4, 4

    grid = []
    for j in range(ny + 1):
        y = -hd + d * (j / ny)
        row = []
        for i in range(nx + 1):
            x = -hw + w * (i / nx)
            row.append(mb.bm.verts.new(Vector((x, y, 0.0))))
        grid.append(row)

    midx = mb._mat_idx("mat_concrete")
    faces = []
    # Exact 2x2 seamless tile repeat per 4.8x4.6 m floor panel (427x445 px/m, zero seam across 2x2 room grid)
    tile_m = TILE_SIZES_M["mat_concrete"]
    for j in range(ny):
        for i in range(nx):
            vs = [grid[j][i], grid[j][i + 1], grid[j + 1][i + 1], grid[j + 1][i]]
            uvs = tuple((2.0 * tile_m * ((v.co.x + hw) / w),
                         2.0 * tile_m * ((v.co.y + hd) / d)) for v in vs)
            f = mb._make_face(vs, uvs, midx, smooth=False)
            if f:
                f.normal_update()
                if f.normal.z < 0.0:
                    f.normal_flip()
                faces.append(f)
    mb._register_island("mat_concrete", FULL_UV, faces, fit_full=True)

    return mb.finalize(mats, smooth_angle_deg=42.0, snap_z_to_zero=False)


def build_ip_room_wall_back(mats):
    """
    24. ip_room_wall_back: Modular 4.80 m wide x 4.00 m tall architectural back wall
    segment (x in [-2.4, +2.4], y in [-0.08, +0.08], z in [0, 4.0]). Interior faces -Y.
    """
    mb = MeshBuilder("ip_room_wall_back")
    w, t, h = 4.80, 0.16, 4.00
    # Main solid studio wall panel
    mb.add_box((w, t, h), center=(0.0, 0.0, h * 0.5), mat="mat_room_wall")
    # Matte-black industrial baseboard trim along interior (-Y) base
    mb.add_box((w, 0.018, 0.12), center=(0.0, -t * 0.5 - 0.009, 0.06), mat="mat_metal_black")
    # Subtle architectural vertical pilaster along outer seam (+X / -X end)
    mb.add_box((0.22, 0.045, h), center=(-w * 0.5 + 0.11, -t * 0.5 - 0.022, h * 0.5),
               mat="mat_room_wall")
    return mb.finalize(mats, smooth_angle_deg=42.0)


def build_ip_room_wall_left(mats):
    """
    25. ip_room_wall_left: Modular 4.60 m long x 4.00 m tall architectural side wall
    segment (x in [-0.08, +0.08], y in [-2.3, +2.3], z in [0, 4.0]). Interior faces +X.
    Includes studio electrical wall outlet box. Reusable on right wall rotated 180 deg.
    """
    mb = MeshBuilder("ip_room_wall_left")
    t, d, h = 0.16, 4.60, 4.00
    mb.add_box((t, d, h), center=(0.0, 0.0, h * 0.5), mat="mat_room_wall")
    # Baseboard along interior (+X) base
    mb.add_box((0.018, d, 0.12), center=(t * 0.5 + 0.009, 0.0, 0.06), mat="mat_metal_black")
    # Architectural pilaster column & studio power outlet box on interior face
    mb.add_box((0.045, 0.22, h), center=(t * 0.5 + 0.022, d * 0.5 - 0.11, h * 0.5),
               mat="mat_room_wall")
    # Dual power outlet box at z = 0.34 m
    mb.add_box((0.026, 0.12, 0.11), center=(t * 0.5 + 0.013, 0.0, 0.34), mat="mat_metal_black")
    mb.add_box((0.008, 0.092, 0.082), center=(t * 0.5 + 0.028, 0.0, 0.34), mat="mat_metal_chrome")
    return mb.finalize(mats, smooth_angle_deg=42.0)


def build_ip_room_wall_right(mats):
    """
    26. ip_room_wall_right: Modular 4.60 m long x 4.00 m tall side wall segment WITH
    recessed studio access door (1.04 x 2.18 m birch door, black steel jamb, chrome lever).
    Interior faces -X.
    """
    mb = MeshBuilder("ip_room_wall_right")
    t, d, h = 0.16, 4.60, 4.00
    hd = d * 0.5

    # Door opening centered at y = -0.35 (near front-right of studio), width 1.04 m, height 2.18 m
    door_cy = -0.35
    door_w = 1.04
    door_h = 2.18
    dy0 = door_cy - door_w * 0.5  # -0.87
    dy1 = door_cy + door_w * 0.5  # +0.17

    # Wall sections framing the true doorway recess (no overlapping faces!)
    len_front = dy0 - (-hd)       # 1.43 m
    len_back = hd - dy1           # 2.13 m
    mb.add_box((t, len_front, h), center=(0.0, -hd + len_front * 0.5, h * 0.5), mat="mat_room_wall")
    mb.add_box((t, len_back, h), center=(0.0, dy1 + len_back * 0.5, h * 0.5), mat="mat_room_wall")
    mb.add_box((t, door_w, h - door_h), center=(0.0, door_cy, door_h + (h - door_h) * 0.5),
               mat="mat_room_wall")

    # Baseboard along interior (-X) base on both sides of doorway
    mb.add_box((0.018, len_front, 0.12), center=(-t * 0.5 - 0.009, -hd + len_front * 0.5, 0.06),
               mat="mat_metal_black")
    mb.add_box((0.018, len_back, 0.12), center=(-t * 0.5 - 0.009, dy1 + len_back * 0.5, 0.06),
               mat="mat_metal_black")

    # Matte-black steel door jamb frame (left, right, top)
    jamb = 0.055
    mb.add_box((t + 0.024, jamb, door_h), center=(0.0, dy0 + jamb * 0.5, door_h * 0.5),
               mat="mat_metal_black")
    mb.add_box((t + 0.024, jamb, door_h), center=(0.0, dy1 - jamb * 0.5, door_h * 0.5),
               mat="mat_metal_black")
    mb.add_box((t + 0.024, door_w, jamb), center=(0.0, door_cy, door_h - jamb * 0.5),
               mat="mat_metal_black")

    # Recessed solid birch studio door leaf + chrome kickplate & lever handle
    leaf_w = door_w - 2.0 * jamb - 0.006
    leaf_h = door_h - jamb - 0.006
    mb.add_beveled_box((0.048, leaf_w, leaf_h), bevel=0.004,
                       center=(0.012, door_cy, leaf_h * 0.5 + 0.003), mat="mat_wood")
    # Chrome lever handles (interior -X and exterior +X)
    handle_y = dy0 + jamb + 0.095
    handle_z = 1.02
    for sx in (-0.018, +0.034):
        s_dir = -1.0 if sx < 0 else +1.0
        mb.add_cylinder(0.024, 0.010, segments=12,
                        matrix=Matrix.Translation((sx, handle_y, handle_z))
                        @ Matrix.Rotation(math.pi * 0.5, 4, 'Y'),
                        mat="mat_metal_chrome")
        mb.add_strut((sx, handle_y, handle_z), (sx + s_dir * 0.052, handle_y, handle_z),
                     0.008, 0.008, segments=8, mat="mat_metal_chrome")
        mb.add_strut((sx + s_dir * 0.052, handle_y, handle_z),
                     (sx + s_dir * 0.052, handle_y + 0.115, handle_z),
                     0.009, 0.008, segments=8, mat="mat_metal_chrome")

    return mb.finalize(mats, smooth_angle_deg=42.0)


def build_ip_room_ceiling_rig(mats):
    """
    27. ip_room_ceiling_rig: Modular 4.80 x 4.60 m studio ceiling slab + structural beams +
    suspended matte-black speed-rail lighting pipe grid (z = 3.74 .. 4.00 m).
    Origin sits at floor level (0, 0, 0) so layouts place it directly at (x, y, 0.0)
    with every vertex within <= 4.0 m per axis of the piece origin.
    """
    mb = MeshBuilder("ip_room_ceiling_rig")
    w, d = 4.80, 4.60
    hw, hd = w * 0.5, d * 0.5

    # Ceiling acoustic slab (z = 3.94 .. 4.00 m)
    mb.add_box((w, d, 0.06), center=(0.0, 0.0, 3.97), mat="mat_room_wall")

    # Two structural ceiling box beams along X (z = 3.86 .. 3.94 m)
    for by in (-1.15, +1.15):
        mb.add_box((w, 0.14, 0.08), center=(0.0, by, 3.90), mat="mat_metal_black")

    # Suspended studio lighting pipe-rail grid (2 pipes along X at z=3.79, 2 along Y at z=3.758)
    # Bottom of lower pipe sits at z = 3.738 m, clearing the 3.70 m ip_sweep_paper stands cleanly.
    z_pipe = 3.79
    pipe_r = 0.020
    for py in (-1.15, +1.15):
        mb.add_cylinder(pipe_r, w, segments=10,
                        matrix=Matrix.Translation((-hw, py, z_pipe))
                        @ Matrix.Rotation(math.pi * 0.5, 4, 'Y'),
                        mat="mat_metal_black")
    for px in (-1.20, +1.20):
        mb.add_cylinder(pipe_r, d, segments=10,
                        matrix=Matrix.Translation((px, -hd, z_pipe - 0.032))
                        @ Matrix.Rotation(-math.pi * 0.5, 4, 'X'),
                        mat="mat_metal_black")
    # 4 vertical suspension drop rods & chrome pipe clamps
    for px in (-1.20, +1.20):
        for py in (-1.15, +1.15):
            mb.add_strut((px, py, z_pipe), (px, py, 3.94), 0.010, 0.010,
                         segments=8, mat="mat_metal_black")
            mb.add_box((0.054, 0.054, 0.064), center=(px, py, z_pipe - 0.016),
                       mat="mat_metal_chrome")

    return mb.finalize(mats, smooth_angle_deg=42.0, snap_z_to_zero=False)


# =============================================================================
# Procedural Shader Builders & Cycles Baking Pipeline (Blender 5.2-Safe)
# =============================================================================

def _enable_material_nodes(mat):
    """Enable node tree safely without triggering Blender 5.2+ Material.use_nodes deprecation."""
    if getattr(mat, "node_tree", None) is None and hasattr(mat, "use_nodes"):
        try:
            mat.use_nodes = True
        except Exception:
            pass


def _find_node_by_type(nt, node_type):
    for node in nt.nodes:
        if node.type == node_type:
            return node
    return None


def _get_socket(node, name, sock_type=None, is_output=False):
    sockets = node.outputs if is_output else node.inputs
    for s in sockets:
        if s.name == name and (sock_type is None or s.type == sock_type):
            return s
    for s in sockets:
        if s.name == name:
            return s
    raise KeyError(f"Socket {name!r} (type={sock_type}) not found on {node.type}")


def _set_or_link(nt, sock, val):
    for lk in list(sock.links):
        nt.links.remove(lk)
    if isinstance(val, bpy.types.NodeSocket):
        nt.links.new(val, sock)
    else:
        sock.default_value = val


def _math(nt, op, a, b=None, clamp=False):
    n = nt.nodes.new("ShaderNodeMath")
    n.operation = op
    n.use_clamp = clamp
    _set_or_link(nt, n.inputs[0], a)
    if b is not None:
        _set_or_link(nt, n.inputs[1], b)
    return n.outputs[0]


def _map_range(nt, val, fmin, fmax, tmin, tmax, clamp=True):
    n = nt.nodes.new("ShaderNodeMapRange")
    n.data_type = 'FLOAT'
    n.clamp = clamp
    _set_or_link(nt, _get_socket(n, "Value", "FLOAT"), val)
    _get_socket(n, "From Min", "FLOAT").default_value = fmin
    _get_socket(n, "From Max", "FLOAT").default_value = fmax
    _get_socket(n, "To Min", "FLOAT").default_value = tmin
    _get_socket(n, "To Max", "FLOAT").default_value = tmax
    return _get_socket(n, "Result", "FLOAT", is_output=True)


def _mix_rgba(nt, fac, col_a, col_b):
    n = nt.nodes.new("ShaderNodeMix")
    n.data_type = 'RGBA'
    n.blend_type = 'MIX'
    n.clamp_factor = True
    _set_or_link(nt, n.inputs[0], fac)
    _set_or_link(nt, _get_socket(n, "A", "RGBA"), col_a)
    _set_or_link(nt, _get_socket(n, "B", "RGBA"), col_b)
    return _get_socket(n, "Result", "RGBA", is_output=True)


def _mix_float(nt, fac, a, b):
    n = nt.nodes.new("ShaderNodeMix")
    n.data_type = 'FLOAT'
    n.clamp_factor = True
    _set_or_link(nt, n.inputs[0], fac)
    _set_or_link(nt, _get_socket(n, "A", "FLOAT"), a)
    _set_or_link(nt, _get_socket(n, "B", "FLOAT"), b)
    return _get_socket(n, "Result", "FLOAT", is_output=True)


def _noise(nt, uv_sock, scale, detail=4.0, roughness=0.5, scale_xyz=(1.0, 1.0, 1.0), offset=(0.0, 0.0, 0.0)):
    mp = nt.nodes.new("ShaderNodeMapping")
    mp.inputs["Location"].default_value = offset
    mp.inputs["Scale"].default_value = scale_xyz
    nt.links.new(uv_sock, mp.inputs["Vector"])

    ns = nt.nodes.new("ShaderNodeTexNoise")
    ns.inputs["Scale"].default_value = scale
    ns.inputs["Detail"].default_value = detail
    ns.inputs["Roughness"].default_value = roughness
    nt.links.new(mp.outputs["Vector"], ns.inputs["Vector"])
    return _get_socket(ns, "Factor", "FLOAT", is_output=True)


def _wave(nt, uv_sock, scale, direction='X', distortion=0.0, detail=2.0, offset=(0.0, 0.0, 0.0)):
    mp = nt.nodes.new("ShaderNodeMapping")
    mp.inputs["Location"].default_value = offset
    nt.links.new(uv_sock, mp.inputs["Vector"])

    wv = nt.nodes.new("ShaderNodeTexWave")
    wv.wave_type = 'BANDS'
    wv.bands_direction = direction
    wv.wave_profile = 'SIN'
    wv.inputs["Scale"].default_value = scale
    wv.inputs["Distortion"].default_value = distortion
    wv.inputs["Detail"].default_value = detail
    nt.links.new(mp.outputs["Vector"], wv.inputs["Vector"])
    return _get_socket(wv, "Factor", "FLOAT", is_output=True)


def _voronoi(nt, uv_sock, scale, offset=(0.0, 0.0, 0.0)):
    mp = nt.nodes.new("ShaderNodeMapping")
    mp.inputs["Location"].default_value = offset
    nt.links.new(uv_sock, mp.inputs["Vector"])

    vo = nt.nodes.new("ShaderNodeTexVoronoi")
    vo.inputs["Scale"].default_value = scale
    nt.links.new(mp.outputs["Vector"], vo.inputs["Vector"])
    return _get_socket(vo, "Distance", "FLOAT", is_output=True)


def _bump(nt, height_sock, strength=0.18, distance=0.002):
    bp = nt.nodes.new("ShaderNodeBump")
    bp.inputs["Strength"].default_value = strength
    bp.inputs["Distance"].default_value = distance
    _set_or_link(nt, bp.inputs["Height"], height_sock)
    return bp.outputs["Normal"]


def _rect_mask(nt, ux, uy, u0, v0, u1, v1):
    """Crisp 0/1 mask for u in [u0, u1) and v in [v0, v1)."""
    m_u0 = _math(nt, 'GREATER_THAN', ux, u0 - 1e-5)
    m_u1 = _math(nt, 'LESS_THAN', ux, u1 + 1e-5)
    m_v0 = _math(nt, 'GREATER_THAN', uy, v0 - 1e-5)
    m_v1 = _math(nt, 'LESS_THAN', uy, v1 + 1e-5)
    return _math(nt, 'MULTIPLY', _math(nt, 'MULTIPLY', m_u0, m_u1), _math(nt, 'MULTIPLY', m_v0, m_v1))


def _greyscale_color(nt, float_val):
    comb = nt.nodes.new("ShaderNodeCombineColor")
    comb.mode = 'RGB'
    for ch in ("Red", "Green", "Blue"):
        _set_or_link(nt, _get_socket(comb, ch, "FLOAT"), float_val)
    return _get_socket(comb, "Color", "RGBA", is_output=True)


def _tile_torus_coords(nt, ux, uy, freq_u, freq_v=None, offset=(0.0, 0.0, 0.0, 0.0)):
    """
    Map 2D UV (ux, uy) in [0, 1]^2 onto a flat-metric 4D torus so 4D procedural noise
    is C-infinity periodic across u=0/1 and v=0/1 with exact isotropic frequency.
    Returns (vec3_socket, w_socket).
    """
    fv = freq_u if freq_v is None else freq_v
    ru = freq_u / (2.0 * math.pi)
    rv = fv / (2.0 * math.pi)

    ang_u = _math(nt, 'MULTIPLY', ux, 2.0 * math.pi)
    ang_v = _math(nt, 'MULTIPLY', uy, 2.0 * math.pi)

    x = _math(nt, 'ADD', offset[0], _math(nt, 'MULTIPLY', ru, _math(nt, 'COSINE', ang_u)))
    y = _math(nt, 'ADD', offset[1], _math(nt, 'MULTIPLY', ru, _math(nt, 'SINE', ang_u)))
    z = _math(nt, 'ADD', offset[2], _math(nt, 'MULTIPLY', rv, _math(nt, 'COSINE', ang_v)))
    w = _math(nt, 'ADD', offset[3], _math(nt, 'MULTIPLY', rv, _math(nt, 'SINE', ang_v)))

    cxyz = nt.nodes.new("ShaderNodeCombineXYZ")
    _set_or_link(nt, cxyz.inputs["X"], x)
    _set_or_link(nt, cxyz.inputs["Y"], y)
    _set_or_link(nt, cxyz.inputs["Z"], z)
    return cxyz.outputs["Vector"], w


def _tile_noise_4d(nt, ux, uy, freq, detail=4.0, roughness=0.5, freq_v=None, offset=(0.0, 0.0, 0.0, 0.0)):
    """100% tile-seamless 4D Perlin/FBM noise on [0, 1]^2."""
    vec, w = _tile_torus_coords(nt, ux, uy, freq, freq_v=freq_v, offset=offset)
    ns = nt.nodes.new("ShaderNodeTexNoise")
    ns.noise_dimensions = '4D'
    _set_or_link(nt, _get_socket(ns, "Vector", "VECTOR"), vec)
    _set_or_link(nt, _get_socket(ns, "W", "FLOAT"), w)
    _get_socket(ns, "Scale", "FLOAT").default_value = 1.0
    _get_socket(ns, "Detail", "FLOAT").default_value = detail
    _get_socket(ns, "Roughness", "FLOAT").default_value = roughness
    return _get_socket(ns, "Factor", "FLOAT", is_output=True)


def _tile_voronoi_4d(nt, ux, uy, freq, freq_v=None, offset=(0.0, 0.0, 0.0, 0.0)):
    """100% tile-seamless 4D Voronoi distance on [0, 1]^2."""
    vec, w = _tile_torus_coords(nt, ux, uy, freq, freq_v=freq_v, offset=offset)
    vo = nt.nodes.new("ShaderNodeTexVoronoi")
    vo.voronoi_dimensions = '4D'
    _set_or_link(nt, _get_socket(vo, "Vector", "VECTOR"), vec)
    _set_or_link(nt, _get_socket(vo, "W", "FLOAT"), w)
    _get_socket(vo, "Scale", "FLOAT").default_value = 1.0
    return _get_socket(vo, "Distance", "FLOAT", is_output=True)


def _tile_sine(nt, coord_sock, cycles, phase=0.0):
    """Exact integer-cycle periodic sine wave in [0, 1] on [0, 1]."""
    arg = _math(nt, 'MULTIPLY', coord_sock, 2.0 * math.pi * float(cycles))
    if abs(phase) > 1e-6:
        arg = _math(nt, 'ADD', arg, phase)
    s = _math(nt, 'SINE', arg)
    return _math(nt, 'ADD', 0.5, _math(nt, 'MULTIPLY', 0.5, s), clamp=True)


def _build_procedural_graph(mat_name, nt):
    """
    Build deterministic procedural graph inside `nt` (on the 1x1 m bake quad).
    All tiling materials use 4D torus-mapped periodic noise / exact integer-cycle waves
    so they wrap seamlessly with zero boundary discontinuities in colour, normal, and rough.
    Returns dict with keys: 'color', 'normal', 'rough', 'metal', 'bsdf', 'emit', 'out'.
    """
    nt.nodes.clear()
    tc = nt.nodes.new("ShaderNodeTexCoord")
    uv = tc.outputs["UV"]
    sep_uv = nt.nodes.new("ShaderNodeSeparateXYZ")
    nt.links.new(uv, sep_uv.inputs["Vector"])
    ux, uy = sep_uv.outputs["X"], sep_uv.outputs["Y"]

    bsdf = nt.nodes.new("ShaderNodeBsdfPrincipled")
    emit = nt.nodes.new("ShaderNodeEmission")
    emit.inputs["Strength"].default_value = 1.0
    out = nt.nodes.new("ShaderNodeOutputMaterial")

    # Deterministic per-material seed offset
    s_idx = list(MATERIAL_SPECS.keys()).index(mat_name) + 1
    off = (SEED * 0.37 + s_idx * 3.13, SEED * 0.71 + s_idx * 1.97, s_idx * 0.53)
    off4 = (SEED * 0.37 + s_idx * 3.13, SEED * 0.71 + s_idx * 1.97,
            s_idx * 1.41 + 2.3, s_idx * 2.17 + 0.9)
    off4_b = (off4[0] + 11.3, off4[1] + 5.7, off4[2] + 8.9, off4[3] + 3.1)

    if mat_name == "mat_paper":
        # Seamless 1.0 m tile: neutral light grey (~0.62 linear ~= 0.81 sRGB) matte backdrop paper
        n_fiber = _tile_noise_4d(nt, ux, uy, freq=68.0, detail=4.0, roughness=0.58, offset=off4)
        n_roll = _tile_noise_4d(nt, ux, uy, freq=36.0, freq_v=8.0, detail=3.0, roughness=0.45, offset=off4_b)
        n_broad = _tile_noise_4d(nt, ux, uy, freq=4.0, detail=2.0, roughness=0.45, offset=off4)
        h_col = _mix_float(nt, 0.30, n_fiber, n_broad)
        h_bump = _mix_float(nt, 0.30, n_fiber, n_roll)
        color = _mix_rgba(nt, h_col, (0.598, 0.598, 0.598, 1.0), (0.642, 0.642, 0.642, 1.0))
        rough = _map_range(nt, n_fiber, 0.25, 0.75, 0.85, 0.92)
        metal = 0.0
        normal = _bump(nt, h_bump, strength=0.45, distance=0.0055)

    elif mat_name == "mat_plaster":
        # Seamless 2.0 m tile: neutral light grey (~0.64 linear ~= 0.82 sRGB) cyclorama plaster
        n_trowel = _tile_noise_4d(nt, ux, uy, freq=4.5, detail=4.0, roughness=0.52, offset=off4)
        n_skim = _tile_noise_4d(nt, ux, uy, freq=28.0, detail=4.0, roughness=0.55, offset=off4_b)
        h = _mix_float(nt, 0.38, n_trowel, n_skim)
        color = _mix_rgba(nt, h, (0.612, 0.612, 0.612, 1.0), (0.664, 0.664, 0.664, 1.0))
        rough = _map_range(nt, h, 0.25, 0.75, 0.74, 0.84)
        metal = 0.0
        normal = _bump(nt, h, strength=0.68, distance=0.018)

    elif mat_name == "mat_concrete":
        # Seamless 2.0 m tile: polished poured studio concrete (trowel clouds + subtle aggregate pores)
        n_cloud = _tile_noise_4d(nt, ux, uy, freq=4.0, detail=4.0, roughness=0.50, offset=off4)
        n_mid = _tile_noise_4d(nt, ux, uy, freq=18.0, detail=4.0, roughness=0.55, offset=off4_b)
        v_pores = _tile_voronoi_4d(nt, ux, uy, freq=42.0, offset=off4)
        # Tiny concrete pinholes/pores where Voronoi cell center distance < 0.24
        pores = _map_range(nt, v_pores, 0.06, 0.24, 1.0, 0.0)
        n_mix = _mix_float(nt, 0.40, n_cloud, n_mid)
        base_col = _mix_rgba(nt, n_mix, (0.135, 0.138, 0.142, 1.0), (0.215, 0.218, 0.222, 1.0))
        color = _mix_rgba(nt, _math(nt, 'MULTIPLY', pores, 0.45), base_col, (0.075, 0.077, 0.080, 1.0))
        rough_base = _map_range(nt, n_mix, 0.22, 0.78, 0.24, 0.46)
        rough = _mix_float(nt, pores, rough_base, 0.72)
        metal = 0.0
        h_bump = _math(nt, 'SUBTRACT', n_mix, _math(nt, 'MULTIPLY', pores, 0.55))
        normal = _bump(nt, h_bump, strength=0.72, distance=0.016)

    elif mat_name == "mat_room_wall":
        # Seamless 2.0 m tile: architectural matte studio grey painted drywall/plaster (roller stipple)
        n_skim = _tile_noise_4d(nt, ux, uy, freq=6.0, detail=3.0, roughness=0.50, offset=off4)
        n_stipple = _tile_noise_4d(nt, ux, uy, freq=48.0, detail=5.0, roughness=0.60, offset=off4_b)
        h = _mix_float(nt, 0.45, n_skim, n_stipple)
        color = _mix_rgba(nt, h, (0.155, 0.158, 0.163, 1.0), (0.195, 0.198, 0.204, 1.0))
        rough = _map_range(nt, h, 0.25, 0.75, 0.78, 0.86)
        metal = 0.0
        normal = _bump(nt, h, strength=0.60, distance=0.008)

    elif mat_name == "mat_metal_black":
        # Seamless 0.5 m tile: matte powder-coated black metal (dielectric paint: metal=0.0, rough~0.55)
        n_coat = _tile_noise_4d(nt, ux, uy, freq=65.0, detail=4.0, roughness=0.58, offset=off4)
        n_soft = _tile_noise_4d(nt, ux, uy, freq=12.0, detail=3.0, roughness=0.50, offset=off4_b)
        h = _mix_float(nt, 0.25, n_coat, n_soft)
        color = _mix_rgba(nt, h, (0.032, 0.033, 0.036, 1.0), (0.052, 0.054, 0.058, 1.0))
        rough = _map_range(nt, h, 0.25, 0.75, 0.50, 0.60)
        metal = 0.0
        normal = _bump(nt, n_coat, strength=0.55, distance=0.006)

    elif mat_name == "mat_metal_chrome":
        # Seamless 0.5 m tile: brushed stainless steel / chrome (metal=1.0)
        n_br = _tile_noise_4d(nt, ux, uy, freq=8.0, freq_v=72.0, detail=4.0, roughness=0.52, offset=off4)
        color = _mix_rgba(nt, n_br, (0.64, 0.65, 0.67, 1.0), (0.76, 0.77, 0.79, 1.0))
        rough = _map_range(nt, n_br, 0.25, 0.75, 0.16, 0.26)
        metal = 1.0
        normal = _bump(nt, n_br, strength=0.50, distance=0.0055)

    elif mat_name == "mat_fabric_black":
        # Seamless 0.5 m tile: woven ripstop matte black nylon (fine weave + reinforced ripstop grid)
        wx = _tile_sine(nt, ux, cycles=44)
        wy = _tile_sine(nt, uy, cycles=44)
        weave = _mix_float(nt, 0.5, wx, wy)
        rx = _math(nt, 'POWER', _tile_sine(nt, ux, cycles=6), 10.0)
        ry = _math(nt, 'POWER', _tile_sine(nt, uy, cycles=6), 10.0)
        rip = _math(nt, 'MAXIMUM', rx, ry)
        n_ten = _tile_noise_4d(nt, ux, uy, freq=5.0, detail=3.0, roughness=0.45, offset=off4)
        h_weave = _math(nt, 'ADD', _math(nt, 'MULTIPLY', weave, 0.65), _math(nt, 'MULTIPLY', rip, 0.35), clamp=True)
        h_col = _mix_float(nt, 0.22, h_weave, n_ten)
        color = _mix_rgba(nt, h_col, (0.026, 0.027, 0.030, 1.0), (0.048, 0.050, 0.054, 1.0))
        rough = _map_range(nt, h_col, 0.20, 0.80, 0.78, 0.90)
        metal = 0.0
        normal = _bump(nt, _mix_float(nt, 0.18, h_weave, n_ten), strength=0.75, distance=0.007)

    elif mat_name == "mat_diffuser":
        # Seamless 0.5 m tile: neutral translucent-white woven diffuser cloth (base color ONLY)
        wx = _tile_sine(nt, ux, cycles=42)
        wy = _tile_sine(nt, uy, cycles=42)
        weave = _mix_float(nt, 0.5, wx, wy)
        color = _mix_rgba(nt, weave, (0.78, 0.78, 0.78, 1.0), (0.85, 0.85, 0.85, 1.0))
        rough = 0.72
        metal = 0.0
        normal = None

    elif mat_name == "mat_foam":
        # 2-zone V-seamless atlas for ip_vflat: u < 0.50 white foamcore, u >= 0.50 black foamcore
        ux2 = _math(nt, 'MULTIPLY', ux, 2.0)
        n_dimple = _tile_noise_4d(nt, ux2, uy, freq=42.0, detail=4.0, roughness=0.55, offset=off4)
        n_board = _tile_noise_4d(nt, ux2, uy, freq=6.0, detail=3.0, roughness=0.48, offset=off4_b)
        h = _mix_float(nt, 0.30, n_dimple, n_board)
        col_w = _mix_rgba(nt, h, (0.78, 0.78, 0.78, 1.0), (0.84, 0.84, 0.84, 1.0))
        col_b = _mix_rgba(nt, h, (0.025, 0.026, 0.028, 1.0), (0.040, 0.042, 0.045, 1.0))
        is_black = _math(nt, 'GREATER_THAN', ux, 0.50)
        color = _mix_rgba(nt, is_black, col_w, col_b)
        rough = _map_range(nt, h, 0.25, 0.75, 0.82, 0.90)
        metal = 0.0
        normal = _bump(nt, h, strength=0.58, distance=0.008)

    elif mat_name == "mat_wood":
        # Seamless 0.8 m tile: Baltic birch plywood (periodic distorted growth rings + fine grain pores)
        distort = _tile_noise_4d(nt, ux, uy, freq=3.0, detail=4.0, roughness=0.52, offset=off4)
        warped_v = _math(nt, 'ADD', uy, _math(nt, 'MULTIPLY', 0.26, _math(nt, 'SUBTRACT', distort, 0.5)))
        rings = _math(nt, 'POWER', _tile_sine(nt, warped_v, cycles=7), 1.5)
        pores = _tile_noise_4d(nt, ux, uy, freq=14.0, freq_v=85.0, detail=4.0, roughness=0.55, offset=off4_b)
        grain = _mix_float(nt, 0.30, rings, pores)
        color = _mix_rgba(nt, grain, (0.34, 0.23, 0.13, 1.0), (0.54, 0.40, 0.25, 1.0))
        rough = _map_range(nt, grain, 0.20, 0.80, 0.54, 0.68)
        metal = 0.0
        normal = _bump(nt, grain, strength=0.72, distance=0.014)

    elif mat_name == "mat_rubber_black":
        # Seamless 0.5 m tile: matte vulcanized rubber (micro-pebble grip & cables)
        v_peb = _tile_voronoi_4d(nt, ux, uy, freq=55.0, offset=off4)
        n_rub = _tile_noise_4d(nt, ux, uy, freq=28.0, detail=4.0, roughness=0.55, offset=off4_b)
        h = _mix_float(nt, 0.45, v_peb, n_rub)
        color = _mix_rgba(nt, h, (0.022, 0.023, 0.025, 1.0), (0.038, 0.040, 0.042, 1.0))
        rough = _map_range(nt, h, 0.25, 0.75, 0.68, 0.80)
        metal = 0.0
        normal = _bump(nt, h, strength=0.62, distance=0.007)

    elif mat_name == "mat_camera":
        # 1024x1024 hero camera atlas matching CAM_* UV tile constants
        n_body = _noise(nt, uv, scale=110.0, detail=4.0, offset=off)
        v_peb = _voronoi(nt, uv, scale=180.0, offset=off)
        w_rib = _wave(nt, uv, scale=65.0, direction='X', offset=off)
        w_knurl = _mix_float(nt, 0.5, _wave(nt, uv, scale=80.0, direction='X', offset=off),
                             _wave(nt, uv, scale=80.0, direction='Y', offset=off))

        # Tile colors
        c_body = _mix_rgba(nt, n_body, (0.035, 0.036, 0.040, 1.0), (0.052, 0.054, 0.058, 1.0))
        c_grip = _mix_rgba(nt, v_peb, (0.020, 0.021, 0.023, 1.0), (0.035, 0.036, 0.038, 1.0))
        c_rib = _mix_rgba(nt, w_rib, (0.018, 0.019, 0.022, 1.0), (0.038, 0.040, 0.044, 1.0))

        # Coated lens glass radial gradient centered at (0.25, 0.25)
        gx = _math(nt, 'SUBTRACT', ux, 0.25)
        gy = _math(nt, 'SUBTRACT', uy, 0.25)
        gr2 = _math(nt, 'ADD', _math(nt, 'MULTIPLY', gx, gx), _math(nt, 'MULTIPLY', gy, gy))
        gr = _map_range(nt, gr2, 0.0, 0.055, 0.0, 1.0)
        c_glass = _mix_rgba(nt, gr, (0.015, 0.030, 0.065, 1.0), (0.045, 0.145, 0.130, 1.0))

        # Rear LCD screen with subtle dark border inside CAM_LCD (0.50..0.75, 0.25..0.50)
        lx = _map_range(nt, ux, 0.50, 0.75, 0.0, 1.0)
        ly = _map_range(nt, uy, 0.25, 0.50, 0.0, 1.0)
        in_scr = _rect_mask(nt, lx, ly, 0.08, 0.10, 0.92, 0.90)
        c_lcd = _mix_rgba(nt, in_scr, (0.018, 0.018, 0.020, 1.0), (0.075, 0.088, 0.102, 1.0))

        c_red = (0.58, 0.022, 0.022, 1.0)
        c_metal = _mix_rgba(nt, n_body, (0.58, 0.60, 0.62, 1.0), (0.70, 0.72, 0.74, 1.0))
        c_dial = _mix_rgba(nt, w_knurl, (0.085, 0.088, 0.094, 1.0), (0.145, 0.148, 0.156, 1.0))

        # Tile masks
        m_grip = _rect_mask(nt, ux, uy, *CAM_GRIP)
        m_rib = _rect_mask(nt, ux, uy, *CAM_RIB)
        m_glass = _rect_mask(nt, ux, uy, *CAM_GLASS)
        m_lcd = _rect_mask(nt, ux, uy, *CAM_LCD)
        m_red = _rect_mask(nt, ux, uy, *CAM_RED)
        m_metal = _rect_mask(nt, ux, uy, *CAM_METAL)
        m_dial = _rect_mask(nt, ux, uy, *CAM_DIAL)

        # Painted magnesium body is dielectric powder-coat (metal=0.0); chrome mount & dials are metal=1.0
        color = c_body
        rough = _map_range(nt, n_body, 0.25, 0.75, 0.42, 0.50)
        metal = 0.0
        height = _math(nt, 'MULTIPLY', n_body, 0.35)

        for msk, col, r_v, met_v, h_v in (
            (m_grip, c_grip, 0.76, 0.0, _math(nt, 'MULTIPLY', v_peb, 0.85)),
            (m_rib, c_rib, 0.72, 0.0, w_rib),
            (m_glass, c_glass, 0.04, 0.0, 0.5),
            (m_lcd, c_lcd, 0.08, 0.0, 0.5),
            (m_red, c_red, 0.30, 0.0, 0.5),
            (m_metal, c_metal, 0.22, 1.0, _math(nt, 'MULTIPLY', n_body, 0.25)),
            (m_dial, c_dial, 0.30, 1.0, _math(nt, 'MULTIPLY', w_knurl, 0.85)),
        ):
            color = _mix_rgba(nt, msk, color, col)
            rough = _mix_float(nt, msk, rough, r_v)
            metal = _mix_float(nt, msk, metal, met_v)
            height = _mix_float(nt, msk, height, h_v)

        normal = _bump(nt, height, strength=0.78, distance=0.009)

    elif mat_name == "mat_accents":
        # 3x2 studio accent atlas: yellow gaffer tape, silver/gold reflector, 3 spare backdrop rolls
        wx = _wave(nt, uv, scale=48.0, direction='X', offset=off)
        wy = _wave(nt, uv, scale=48.0, direction='Y', offset=off)
        weave = _mix_float(nt, 0.5, wx, wy)
        crinkle = _noise(nt, uv, scale=32.0, detail=5.0, roughness=0.58, offset=off)
        p_grain = _noise(nt, uv, scale=75.0, detail=3.0, offset=(off[0] + 2.0, off[1], 0.0))

        c_tape = _mix_rgba(nt, weave, (0.68, 0.48, 0.025, 1.0), (0.78, 0.57, 0.040, 1.0))
        c_silv = _mix_rgba(nt, crinkle, (0.70, 0.72, 0.75, 1.0), (0.86, 0.87, 0.90, 1.0))
        c_gold = _mix_rgba(nt, crinkle, (0.68, 0.45, 0.11, 1.0), (0.86, 0.62, 0.19, 1.0))
        c_grn = _mix_rgba(nt, p_grain, (0.045, 0.36, 0.095, 1.0), (0.065, 0.42, 0.115, 1.0))
        c_blu = _mix_rgba(nt, p_grain, (0.075, 0.16, 0.32, 1.0), (0.100, 0.21, 0.39, 1.0))
        c_ter = _mix_rgba(nt, p_grain, (0.42, 0.14, 0.07, 1.0), (0.50, 0.18, 0.09, 1.0))

        m_silv = _rect_mask(nt, ux, uy, *ACC_REFL_SILVER)
        m_gold = _rect_mask(nt, ux, uy, *ACC_REFL_GOLD)
        m_grn = _rect_mask(nt, ux, uy, *ACC_ROLL_GREEN)
        m_blu = _rect_mask(nt, ux, uy, *ACC_ROLL_BLUE)
        m_ter = _rect_mask(nt, ux, uy, *ACC_ROLL_TERRA)

        color = c_tape
        rough = 0.76
        metal = 0.0
        height = _math(nt, 'MULTIPLY', weave, 0.70)

        for msk, col, r_v, met_v, h_v in (
            (m_silv, c_silv, 0.26, 1.0, crinkle),
            (m_gold, c_gold, 0.28, 1.0, crinkle),
            (m_grn, c_grn, 0.88, 0.0, _math(nt, 'MULTIPLY', p_grain, 0.45)),
            (m_blu, c_blu, 0.88, 0.0, _math(nt, 'MULTIPLY', p_grain, 0.45)),
            (m_ter, c_ter, 0.88, 0.0, _math(nt, 'MULTIPLY', p_grain, 0.45)),
        ):
            color = _mix_rgba(nt, msk, color, col)
            rough = _mix_float(nt, msk, rough, r_v)
            metal = _mix_float(nt, msk, metal, met_v)
            height = _mix_float(nt, msk, height, h_v)

        normal = _bump(nt, height, strength=0.70, distance=0.010)

    else:
        raise ValueError(f"Unknown material spec: {mat_name}")

    return {
        "color": color,
        "normal": normal,
        "rough": rough,
        "metal": metal,
        "bsdf": bsdf,
        "emit": emit,
        "out": out,
    }


def _create_bake_quad():
    """Create a temporary 1x1 m flat quad in XY with exact [0, 1] UVs for texture baking."""
    bm = bmesh.new()
    uv_layer = bm.loops.layers.uv.verify()
    v0 = bm.verts.new((0.0, 0.0, 0.0))
    v1 = bm.verts.new((1.0, 0.0, 0.0))
    v2 = bm.verts.new((1.0, 1.0, 0.0))
    v3 = bm.verts.new((0.0, 1.0, 0.0))
    f = bm.faces.new((v0, v1, v2, v3))
    for loop, uv in zip(f.loops, ((0.0, 0.0), (1.0, 0.0), (1.0, 1.0), (0.0, 1.0))):
        loop[uv_layer].uv = uv
    mesh = bpy.data.meshes.new("_tmp_bake_quad")
    bm.to_mesh(mesh)
    bm.free()
    obj = bpy.data.objects.new("_tmp_bake_quad", mesh)
    bpy.context.scene.collection.objects.link(obj)
    return obj


def _bake_pass(bake_obj, proc_mat, bake_tex_node, abs_path, res, colorspace, bake_type):
    """Bake a single Cycles pass into a new Image datablock and save as RGB PNG."""
    img_name = os.path.basename(abs_path)
    img = bpy.data.images.new(img_name, width=res, height=res, alpha=False, float_buffer=False)
    try:
        img.colorspace_settings.name = colorspace
    except Exception:
        pass
    img.filepath_raw = abs_path
    img.file_format = 'PNG'

    nt = proc_mat.node_tree
    bake_tex_node.image = img
    for n in nt.nodes:
        n.select = False
    bake_tex_node.select = True
    nt.nodes.active = bake_tex_node

    bpy.context.view_layer.update()
    bpy.ops.object.bake(type=bake_type)
    img.save()
    return img


def create_and_bake_materials(tex_dir):
    """
    Create all 13 studio materials, bake procedural maps via Cycles into `tex_dir`,
    and wire clean final Principled BSDF graphs referencing ONLY the baked PNGs.
    Returns (materials_dict, baked_files_list).
    """
    scene = bpy.context.scene
    try:
        scene.render.engine = 'CYCLES'
    except Exception as exc:
        print(f"[warn] could not set CYCLES engine: {exc}")
    try:
        scene.cycles.device = 'CPU'
        scene.cycles.samples = 4
        scene.cycles.use_denoising = False
        scene.cycles.use_adaptive_sampling = False
        scene.cycles.seed = SEED
    except Exception:
        pass
    try:
        scene.render.bake.use_selected_to_active = False
        scene.render.bake.use_clear = True
        scene.render.bake.margin = 4
        scene.render.bake.margin_type = 'EXTEND'
        scene.render.bake.normal_space = 'TANGENT'
        scene.render.bake.normal_r = 'POS_X'
        scene.render.bake.normal_g = 'POS_Y'
        scene.render.bake.normal_b = 'POS_Z'
    except Exception:
        pass

    bake_obj = _create_bake_quad()
    bpy.ops.object.select_all(action='DESELECT')
    bake_obj.select_set(True)
    bpy.context.view_layer.objects.active = bake_obj

    materials = {}
    baked_files = []

    for mat_name, (col_res, aux_res) in MATERIAL_SPECS.items():
        # Temporary procedural material used ONLY during Cycles bake
        proc_mat = bpy.data.materials.new(f"_proc_{mat_name}")
        _enable_material_nodes(proc_mat)
        nt = proc_mat.node_tree
        g = _build_procedural_graph(mat_name, nt)
        bake_tex_node = nt.nodes.new("ShaderNodeTexImage")

        bake_obj.data.materials.clear()
        bake_obj.data.materials.append(proc_mat)

        def link_surface(shader_out_sock):
            surf_in = g["out"].inputs["Surface"]
            for lk in list(surf_in.links):
                nt.links.remove(lk)
            nt.links.new(shader_out_sock, surf_in)

        # 1. Base Color (<mat>_color.png, sRGB)
        col_path = os.path.join(tex_dir, f"{mat_name}_color.png")
        _set_or_link(nt, g["emit"].inputs["Color"], g["color"])
        link_surface(g["emit"].outputs["Emission"])
        img_color = _bake_pass(bake_obj, proc_mat, bake_tex_node, col_path, col_res, "sRGB", "EMIT")
        baked_files.append(col_path)

        img_normal = None
        img_rough = None
        img_metal = None

        # Diffuser bakes base colour ONLY (on/off emission switched by game material constants)
        if mat_name != "mat_diffuser":
            # 2. Normal (<mat>_normal.png, Non-Color, OpenGL +Y tangent space)
            norm_path = os.path.join(tex_dir, f"{mat_name}_normal.png")
            if g["normal"] is not None:
                _set_or_link(nt, _get_socket(g["bsdf"], "Normal", "VECTOR"), g["normal"])
            link_surface(g["bsdf"].outputs["BSDF"])
            img_normal = _bake_pass(bake_obj, proc_mat, bake_tex_node, norm_path, aux_res, "Non-Color", "NORMAL")
            baked_files.append(norm_path)

            # 3. Roughness (<mat>_rough.png, Non-Color greyscale)
            rough_path = os.path.join(tex_dir, f"{mat_name}_rough.png")
            _set_or_link(nt, g["emit"].inputs["Color"], _greyscale_color(nt, g["rough"]))
            link_surface(g["emit"].outputs["Emission"])
            img_rough = _bake_pass(bake_obj, proc_mat, bake_tex_node, rough_path, aux_res, "Non-Color", "EMIT")
            baked_files.append(rough_path)

            # 4. Metallic (<mat>_metal.png, Non-Color greyscale)
            metal_path = os.path.join(tex_dir, f"{mat_name}_metal.png")
            _set_or_link(nt, g["emit"].inputs["Color"], _greyscale_color(nt, g["metal"]))
            link_surface(g["emit"].outputs["Emission"])
            img_metal = _bake_pass(bake_obj, proc_mat, bake_tex_node, metal_path, aux_res, "Non-Color", "EMIT")
            baked_files.append(metal_path)

        # Clean up temporary procedural material
        bake_obj.data.materials.clear()
        bpy.data.materials.remove(proc_mat)

        # Build clean final material referencing ONLY baked PNG images
        final_mat = bpy.data.materials.new(mat_name)
        _enable_material_nodes(final_mat)
        fnt = final_mat.node_tree
        fnt.nodes.clear()

        f_out = fnt.nodes.new("ShaderNodeOutputMaterial")
        f_bsdf = fnt.nodes.new("ShaderNodeBsdfPrincipled")
        fnt.links.new(f_bsdf.outputs["BSDF"], f_out.inputs["Surface"])

        tex_col = fnt.nodes.new("ShaderNodeTexImage")
        tex_col.image = img_color
        fnt.links.new(tex_col.outputs["Color"], _get_socket(f_bsdf, "Base Color", "RGBA"))

        if mat_name == "mat_diffuser":
            _get_socket(f_bsdf, "Roughness", "FLOAT").default_value = 0.72
            _get_socket(f_bsdf, "Metallic", "FLOAT").default_value = 0.0
            try:
                _get_socket(f_bsdf, "Emission Color", "RGBA").default_value = (1.0, 0.98, 0.95, 1.0)
                _get_socket(f_bsdf, "Emission Strength", "FLOAT").default_value = 0.0
            except KeyError:
                pass
        else:
            tex_rough = fnt.nodes.new("ShaderNodeTexImage")
            tex_rough.image = img_rough
            fnt.links.new(tex_rough.outputs["Color"], _get_socket(f_bsdf, "Roughness", "FLOAT"))

            tex_metal = fnt.nodes.new("ShaderNodeTexImage")
            tex_metal.image = img_metal
            fnt.links.new(tex_metal.outputs["Color"], _get_socket(f_bsdf, "Metallic", "FLOAT"))

            tex_norm = fnt.nodes.new("ShaderNodeTexImage")
            tex_norm.image = img_normal
            nmap = fnt.nodes.new("ShaderNodeNormalMap")
            nmap.space = 'TANGENT'
            fnt.links.new(tex_norm.outputs["Color"], _get_socket(nmap, "Color", "RGBA"))
            fnt.links.new(nmap.outputs["Normal"], _get_socket(f_bsdf, "Normal", "VECTOR"))

        materials[mat_name] = final_mat

    # Remove temporary bake quad object & mesh
    bake_mesh = bake_obj.data
    bpy.data.objects.remove(bake_obj, do_unlink=True)
    bpy.data.meshes.remove(bake_mesh)

    return materials, baked_files


# =============================================================================
# Preset Studio Layouts & Light Anchors (`layouts.json`)
# =============================================================================

def _sandbag_on_leg(stand_xy, stand_yaw_deg, local_leg_deg=150.0, dist=0.20):
    """
    Place a sandbag draped cleanly across a horizontal stand leg/spreader bar at z = 0.0.
    On standard light stands (low horizontal spreader at z=0.042 m), use dist=0.20 m on a rear leg
    (local_leg_deg=150 or 30). On C-stands, use local_leg_deg=-90 (lowest horizontal leg at z=0.042 m)
    with dist=0.22 m so the bridge clears z=0.055 m with zero clipping.
    """
    ang = math.radians(stand_yaw_deg + local_leg_deg)
    sx = stand_xy[0] + dist * math.cos(ang)
    sy = stand_xy[1] + dist * math.sin(ang)
    # Sandbag pouches lie along local X, straddling a leg running along local Y
    bag_yaw = stand_yaw_deg + local_leg_deg - 90.0
    return {
        "piece": "ip_sandbag",
        "position": [round(sx, 3), round(sy, 3), 0.0],
        "yaw_degrees": round(bag_yaw, 1),
        "scale": 1.0,
        "variant": "default",
    }


def _cable_from_stand(stand_xy, trail_dir_xy, start_offset=0.34):
    """
    Place a floor cable starting cleanly outside the stand base (offset by `start_offset`
    along `trail_dir_xy`, routed away from sandbags) and trailing outward ~1.9 m.
    """
    d = Vector((trail_dir_xy[0], trail_dir_xy[1])).normalized()
    # Cable local entry plug sits ~0.97 m from origin along (-cos 25 deg, -sin 25 deg)
    cx = stand_xy[0] + d.x * (start_offset + 0.97)
    cy = stand_xy[1] + d.y * (start_offset + 0.97)
    yaw = math.degrees(math.atan2(d.y, d.x)) - 25.0
    return {
        "piece": "ip_cable_floor",
        "position": [round(cx, 3), round(cy, 3), 0.0],
        "yaw_degrees": round(yaw, 1),
        "scale": 1.0,
        "variant": "default",
    }


def _light_item(piece, pos, target_xy, color_temp_k, intensity, local_anchors, variant="lit", scale=1.0):
    yaw = round(yaw_to_target(pos[0], pos[1], target_xy[0], target_xy[1]), 1)
    la = local_anchors[piece]
    wa = transform_anchor(la, pos, yaw, scale=scale)
    return {
        "piece": piece,
        "position": [round(pos[0], 3), round(pos[1], 3), round(pos[2], 3)],
        "yaw_degrees": yaw,
        "scale": scale,
        "variant": variant,
        "light_anchor": {
            "local_position": la["position"],
            "local_direction": la["direction"],
            "world_position": wa["world_position"],
            "world_direction": wa["world_direction"],
            "color_temp_k": color_temp_k,
            "relative_intensity": intensity,
            "emitter_shape": la["emitter_shape"],
            "emitter_size_m": la["emitter_size_m"],
            "beam_angle_deg": la["beam_angle_deg"],
        },
    }


def _room_shell_items():
    """Modular split room shell pieces assembling a 9.6 x 9.2 x 4.0 m open-front studio."""
    items = []
    # 2x2 polished concrete floor tiles (covering x in [-4.8, 4.8], y in [-4.6, 4.6])
    for fx in (-2.4, +2.4):
        for fy in (-2.3, +2.3):
            items.append({
                "piece": "ip_room_floor",
                "position": [fx, fy, 0.0],
                "yaw_degrees": 0.0,
                "scale": 1.0,
                "variant": "default",
            })
    # Back wall (+Y = 4.60 interior): 2 segments
    for wx in (-2.4, +2.4):
        items.append({
            "piece": "ip_room_wall_back",
            "position": [wx, 4.68, 0.0],
            "yaw_degrees": 0.0,
            "scale": 1.0,
            "variant": "default",
        })
    # Left wall (-X = -4.80 interior): 2 segments
    for wy in (-2.3, +2.3):
        items.append({
            "piece": "ip_room_wall_left",
            "position": [-4.88, wy, 0.0],
            "yaw_degrees": 0.0,
            "scale": 1.0,
            "variant": "default",
        })
    # Right wall (+X = +4.80 interior): front half with studio door, back half solid (rotated 180)
    items.append({
        "piece": "ip_room_wall_right",
        "position": [4.88, -2.3, 0.0],
        "yaw_degrees": 0.0,
        "scale": 1.0,
        "variant": "default",
    })
    items.append({
        "piece": "ip_room_wall_left",
        "position": [4.88, 2.3, 0.0],
        "yaw_degrees": 180.0,
        "scale": 1.0,
        "variant": "default",
    })
    # 2x2 modular ceiling slabs + lighting pipe grid
    for cx in (-2.4, +2.4):
        for cy in (-2.3, +2.3):
            items.append({
                "piece": "ip_room_ceiling_rig",
                "position": [cx, cy, 0.0],
                "yaw_degrees": 0.0,
                "scale": 1.0,
                "variant": "default",
            })
    return items


def build_layouts_data(local_anchors):
    """Build the 4 preset studio arrangements with exact world & local light anchors."""
    presets = {}

    # 1. Backdrop and three-point lights
    octa_pos = [-2.35, -2.20, 0.0]
    rect_pos = [+2.10, -1.75, 0.0]
    strip_pos = [+2.05, +1.45, 0.0]
    octa_item = _light_item("ip_softbox_octa", octa_pos, (0.0, 0.0), 5600, 1.00, local_anchors)
    rect_item = _light_item("ip_softbox_rect", rect_pos, (0.0, 0.0), 5600, 0.45, local_anchors)
    strip_item = _light_item("ip_stripbox", strip_pos, (0.0, 0.0), 6000, 0.75, local_anchors)

    presets["Backdrop and three-point lights"] = {
        "description": "6 m paper sweep with classic 3-point portrait lighting (boom octabox key front-left, rect softbox fill front-right, stripbox rim behind-right), white V-flat bounce facing subject, apple box, and studio dressing.",
        "items": [
            {"piece": "ip_sweep_paper", "position": [0.0, 1.05, 0.0], "yaw_degrees": 0.0, "scale": 1.0, "variant": "mid_grey"},
            {"piece": "ip_gaffer_mark", "position": [0.0, 0.0, 0.0], "yaw_degrees": 0.0, "scale": 1.0, "variant": "default"},
            octa_item,
            rect_item,
            strip_item,
            {
                "piece": "ip_vflat",
                "position": [-2.50, 1.05, 0.0],
                "yaw_degrees": 55.0,
                "scale": 1.0,
                "variant": "white_toward_subject",
                "note": "Open white V-side faces subject at origin (+X/-Y) as fill bounce; black side faces outward (-X/+Y).",
            },
            {"piece": "ip_apple_box_full", "position": [-0.90, 0.55, 0.0], "yaw_degrees": 18.0, "scale": 1.0, "variant": "default"},
            _sandbag_on_leg(octa_pos, octa_item["yaw_degrees"], local_leg_deg=150.0, dist=0.20),
            _sandbag_on_leg(rect_pos, rect_item["yaw_degrees"], local_leg_deg=30.0, dist=0.20),
            _sandbag_on_leg(strip_pos, strip_item["yaw_degrees"], local_leg_deg=150.0, dist=0.20),
            _cable_from_stand(octa_pos, (-0.98, -0.20)),
            _cable_from_stand(rect_pos, (0.98, -0.15)),
            _cable_from_stand(strip_pos, (0.92, 0.38)),
        ],
    }

    # 2. Full studio
    full_items = _room_shell_items()
    full_items.extend([
        {"piece": "ip_sweep_paper", "position": [0.0, 1.05, 0.0], "yaw_degrees": 0.0, "scale": 1.0, "variant": "white"},
        {"piece": "ip_gaffer_mark", "position": [0.0, 0.0, 0.0], "yaw_degrees": 0.0, "scale": 1.0, "variant": "default"},
        octa_item,
        rect_item,
        strip_item,
        {
            "piece": "ip_vflat",
            "position": [-3.35, 0.75, 0.0],
            "yaw_degrees": 62.0,
            "scale": 1.0,
            "variant": "white_toward_subject",
            "note": "Open white V-side faces subject at origin (+X/-Y) as fill bounce; black side faces outward (-X/+Y).",
        },
        {"piece": "ip_camera_tripod", "position": [0.0, -3.55, 0.0], "yaw_degrees": 180.0, "scale": 1.0, "variant": "default"},
        {"piece": "ip_backdrop_rack", "position": [-4.50, 2.75, 0.0], "yaw_degrees": 90.0, "scale": 1.0, "variant": "default"},
        {"piece": "ip_posing_bench", "position": [3.90, 0.50, 0.0], "yaw_degrees": -90.0, "scale": 1.0, "variant": "default"},
        {"piece": "ip_posing_stool", "position": [-4.05, -3.55, 0.0], "yaw_degrees": 0.0, "scale": 1.0, "variant": "default"},
        {"piece": "ip_apple_box_full", "position": [-4.00, -1.65, 0.0], "yaw_degrees": 0.0, "scale": 1.0, "variant": "default"},
        {"piece": "ip_apple_box_half", "position": [-4.00, -1.05, 0.0], "yaw_degrees": 12.0, "scale": 1.0, "variant": "default"},
        {"piece": "ip_stand_light", "position": [3.95, 3.65, 0.0], "yaw_degrees": 0.0, "scale": 1.0, "variant": "default"},
        _sandbag_on_leg(octa_pos, octa_item["yaw_degrees"], local_leg_deg=150.0, dist=0.20),
        _sandbag_on_leg(rect_pos, rect_item["yaw_degrees"], local_leg_deg=30.0, dist=0.20),
        _sandbag_on_leg(strip_pos, strip_item["yaw_degrees"], local_leg_deg=150.0, dist=0.20),
        _cable_from_stand(octa_pos, (-0.98, -0.20)),
        _cable_from_stand(rect_pos, (0.98, -0.15)),
        _cable_from_stand(strip_pos, (0.92, 0.38)),
    ])
    presets["Full studio"] = {
        "description": "Complete open-front 9.6 x 9.2 x 4.0 m concrete-floor studio with ceiling pipe grid, 6 m white paper sweep, 3-point lights, camera on tripod, spare roll rack, posing bench, stool, and apple boxes.",
        "items": full_items,
    }

    # 3. Cyclorama
    bd_pos = [-0.45, -2.05, 0.0]
    sl_pos = [-2.15, +1.25, 0.0]
    sr_pos = [+2.15, +1.25, 0.0]
    bd_item = _light_item("ip_beauty_dish", bd_pos, (0.0, 0.0), 5500, 1.00, local_anchors)
    sl_item = _light_item("ip_stripbox", sl_pos, (0.0, 0.0), 6200, 0.70, local_anchors)
    sr_item = _light_item("ip_stripbox", sr_pos, (0.0, 0.0), 6200, 0.70, local_anchors)

    presets["Cyclorama"] = {
        "description": "8 m U-cove infinity cyclorama with gridded beauty dish editorial key, dual symmetric stripbox rim lights, clamshell fill reflector, and posing cube.",
        "items": [
            {"piece": "ip_cyc", "position": [0.0, 0.70, 0.0], "yaw_degrees": 0.0, "scale": 1.0, "variant": "white"},
            {"piece": "ip_gaffer_mark", "position": [0.0, 0.0, 0.0], "yaw_degrees": 0.0, "scale": 1.0, "variant": "default"},
            bd_item,
            sl_item,
            sr_item,
            {"piece": "ip_reflector", "position": [1.15, -1.55, 0.0], "yaw_degrees": round(yaw_to_target(1.15, -1.55, 0.0, 0.0), 1), "scale": 1.0, "variant": "silver"},
            {"piece": "ip_posing_cube", "position": [0.95, 0.35, 0.0], "yaw_degrees": -20.0, "scale": 1.0, "variant": "default"},
            _sandbag_on_leg(bd_pos, bd_item["yaw_degrees"], local_leg_deg=150.0, dist=0.20),
            _sandbag_on_leg(sl_pos, sl_item["yaw_degrees"], local_leg_deg=30.0, dist=0.20),
            _sandbag_on_leg(sr_pos, sr_item["yaw_degrees"], local_leg_deg=150.0, dist=0.20),
            _cable_from_stand(bd_pos, (-0.75, -0.66)),
            _cable_from_stand(sl_pos, (-0.42, -0.91)),
            _cable_from_stand(sr_pos, (0.42, -0.91)),
        ],
    }

    # 4. Low-key
    fr_pos = [-2.05, -1.55, 0.0]
    fr_item = _light_item("ip_fresnel", fr_pos, (0.0, 0.0), 3400, 1.00, local_anchors)
    # Flag positioned perpendicular to the 35-deg Fresnel beam so its black cloth spans
    # +6.6 deg .. +31.7 deg off-axis at ~1.25 m from the lens (cutting backdrop-side spill
    # inside the 17.5 deg half-cone while keeping the 0 deg subject beam unobstructed).
    flag_pos = [-1.65, +0.23, 0.0]
    flag_yaw = -53.0
    refl_pos = [+1.55, -0.75, 0.0]

    presets["Low-key"] = {
        "description": "Dramatic low-key setup with black-tinted paper sweep, single warm tungsten Fresnel key, C-stand black flag cutting backdrop spill along the beam edge, silver edge-fill reflector, and posing stool.",
        "items": [
            {"piece": "ip_sweep_paper", "position": [0.0, 1.05, 0.0], "yaw_degrees": 0.0, "scale": 1.0, "variant": "black"},
            {"piece": "ip_gaffer_mark", "position": [0.0, 0.0, 0.0], "yaw_degrees": 0.0, "scale": 1.0, "variant": "default"},
            fr_item,
            {
                "piece": "ip_flag",
                "position": flag_pos,
                "yaw_degrees": flag_yaw,
                "scale": 1.0,
                "variant": "default",
                "note": "Cuts the backdrop-facing half (+6.6 to +17.5 deg) of the 35-deg Fresnel cone to keep spill off the black sweep.",
            },
            {"piece": "ip_reflector", "position": refl_pos, "yaw_degrees": round(yaw_to_target(refl_pos[0], refl_pos[1], 0.0, 0.0), 1), "scale": 1.0, "variant": "silver"},
            {"piece": "ip_posing_stool", "position": [0.85, 0.30, 0.0], "yaw_degrees": 0.0, "scale": 1.0, "variant": "default"},
            _sandbag_on_leg(fr_pos, fr_item["yaw_degrees"], local_leg_deg=-90.0, dist=0.22),
            _sandbag_on_leg(flag_pos, flag_yaw, local_leg_deg=-90.0, dist=0.22),
            _cable_from_stand(fr_pos, (-0.96, -0.28)),
        ],
    }

    return {
        "version": 1,
        "convention": {
            "units": "metres",
            "up_axis": "+Z",
            "subject_origin": [0.0, 0.0, 0.0],
            "subject_facing": [0.0, -1.0, 0.0],
            "subject_chest_height_m": 1.30,
            "piece_canonical_front": [0.0, -1.0, 0.0],
            "yaw_rotation": "CCW degrees around +Z (Blender right-handed)",
            "diffuser_on_off": "Single material mat_diffuser (base colour baked only); plugin drives on/off and colour temperature via per-material emissive constant.",
            "tintable_materials": ["mat_paper", "mat_plaster"],
        },
        "piece_light_anchors": local_anchors,
        "presets": presets,
    }


# =============================================================================
# Mesh Inspection & Report Generation
# =============================================================================

def inspect_piece(obj):
    """Compute exact STUDIO_REPORT metrics directly from the finalized mesh datablock."""
    mesh = obj.data
    verts = len(mesh.vertices)
    tris = sum(len(p.vertices) - 2 for p in mesh.polygons)
    ngons = sum(1 for p in mesh.polygons if len(p.vertices) > 4)

    used_v = set()
    for p in mesh.polygons:
        for vi in p.vertices:
            used_v.add(vi)
    loose_verts = verts - len(used_v)

    if verts > 0:
        xs = [v.co.x for v in mesh.vertices]
        ys = [v.co.y for v in mesh.vertices]
        zs = [v.co.z for v in mesh.vertices]
        bbox_min = [round(min(xs), 4), round(min(ys), 4), round(min(zs), 4)]
        bbox_max = [round(max(xs), 4), round(max(ys), 4), round(max(zs), 4)]
    else:
        bbox_min = [0.0, 0.0, 0.0]
        bbox_max = [0.0, 0.0, 0.0]

    uv_oor = 0
    uv_layer = mesh.uv_layers.active
    if uv_layer is not None:
        uv_data = uv_layer.data
        eps = 1e-4
        mat_names = [m.name if m is not None else "" for m in mesh.materials]
        for p in mesh.polygons:
            mname = mat_names[p.material_index] if p.material_index < len(mat_names) else ""
            # Seamless tiling materials intentionally use world-scaled UVs outside [0, 1].
            if mname in TILE_SIZES_M:
                continue
            bad = False
            for li in p.loop_indices:
                u, v = uv_data[li].uv
                if mname == "mat_foam":
                    # mat_foam tiles seamlessly along V; only U must stay inside [0, 1].
                    if u < -eps or u > 1.0 + eps:
                        bad = True
                        break
                else:
                    if u < -eps or u > 1.0 + eps or v < -eps or v > 1.0 + eps:
                        bad = True
                        break
            if bad:
                uv_oor += 1

    return {
        "verts": verts,
        "tris": tris,
        "materials": [m.name for m in mesh.materials if m is not None],
        "bbox_min": bbox_min,
        "bbox_max": bbox_max,
        "uv_out_of_range_faces": uv_oor,
        "ngons": ngons,
        "loose_verts": loose_verts,
    }


def clear_scene():
    """Start from a completely empty Blender scene."""
    for obj in list(bpy.data.objects):
        bpy.data.objects.remove(obj, do_unlink=True)
    for col in list(bpy.data.collections):
        bpy.data.collections.remove(col)
    for block in (bpy.data.meshes, bpy.data.materials, bpy.data.images,
                  bpy.data.cameras, bpy.data.lights, bpy.data.curves):
        for item in list(block):
            block.remove(item)


def parse_args():
    argv = sys.argv
    if "--" in argv:
        argv = argv[argv.index("--") + 1:]
    else:
        argv = []
    parser = argparse.ArgumentParser(description="Build modular photo-studio prop set.")
    parser.add_argument("--out", required=True, help="Output directory for studio_set.blend, layouts.json, textures/")
    return parser.parse_args(argv)


def main():
    args = parse_args()
    out_dir = os.path.abspath(args.out)
    tex_dir = os.path.join(out_dir, "textures")
    os.makedirs(tex_dir, exist_ok=True)

    clear_scene()

    # Bake procedural textures and create clean final Principled BSDF materials
    materials, baked_files = create_and_bake_materials(tex_dir)

    # Build all 27 modular pieces (one collection per piece, identity transforms)
    builders = [
        build_ip_sweep_paper,
        build_ip_cyc,
        build_ip_stand_light,
        build_ip_softbox_rect,
        build_ip_softbox_octa,
        build_ip_stripbox,
        build_ip_beauty_dish,
        build_ip_fresnel,
        build_ip_vflat,
        build_ip_reflector,
        build_ip_flag,
        build_ip_apple_box_full,
        build_ip_apple_box_half,
        build_ip_apple_box_quarter,
        build_ip_posing_stool,
        build_ip_posing_cube,
        build_ip_posing_bench,
        build_ip_camera_tripod,
        build_ip_backdrop_rack,
        build_ip_sandbag,
        build_ip_cable_floor,
        build_ip_gaffer_mark,
        build_ip_room_floor,
        build_ip_room_wall_back,
        build_ip_room_wall_left,
        build_ip_room_wall_right,
        build_ip_room_ceiling_rig,
    ]

    pieces_objs = {}
    local_anchors = {}
    piece_stats = {}

    for fn in builders:
        obj, anchor = fn(materials)
        pieces_objs[obj.name] = obj
        if anchor is not None:
            local_anchors[obj.name] = anchor
        piece_stats[obj.name] = inspect_piece(obj)

    # Build and write layouts.json
    layouts_data = build_layouts_data(local_anchors)
    layouts_path = os.path.join(out_dir, "layouts.json")
    with open(layouts_path, "w", encoding="utf-8") as fh:
        json.dump(layouts_data, fh, indent=2)

    # Compute per-layout totals for STUDIO_REPORT
    layout_totals = {}
    for preset_name, preset in layouts_data["presets"].items():
        total_verts = 0
        total_tris = 0
        light_count = 0
        for item in preset["items"]:
            st = piece_stats[item["piece"]]
            total_verts += st["verts"]
            total_tris += st["tris"]
            if "light_anchor" in item:
                light_count += 1
        layout_totals[preset_name] = {
            "piece_count": len(preset["items"]),
            "light_count": light_count,
            "total_verts": total_verts,
            "total_tris": total_tris,
        }

    # Save studio_set.blend with relative texture paths (//textures/...)
    blend_path = os.path.join(out_dir, "studio_set.blend")
    bpy.ops.wm.save_as_mainfile(filepath=blend_path, relative_remap=True)

    # Measure total baked PNG payload
    tex_bytes = sum(os.path.getsize(p) for p in baked_files if os.path.exists(p))

    report = {
        "pieces": piece_stats,
        "layouts": layout_totals,
        "textures": {
            "file_count": len(baked_files),
            "total_bytes": tex_bytes,
            "total_mb": round(tex_bytes / (1024.0 * 1024.0), 3),
        },
    }
    print("STUDIO_REPORT " + json.dumps(report, separators=(",", ":")))


if __name__ == "__main__":
    main()


