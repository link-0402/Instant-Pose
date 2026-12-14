"""Merge the bg exporter's manifest.json and the layout generator's layouts.json into Instant Pose's studio catalog.

    python tools/studio-set/make_catalog.py MANIFEST LAYOUTS -o InstantPose/Resources/Studio [--groups GROUPS.json] [--no-copy] [--strict]
    python tools/studio-set/make_catalog.py --self-test

Writes OUT/studio.json (read by InstantPose/Game/StudioSets.cs) and copies every file the manifest lists into OUT/files/ (the plugin serves
them to Penumbra from there). All conversion to game space happens here, so the plugin only does game-space maths:

  * Blender (metres, Z up, subject at the origin facing -Y) to game: game = (x, z, -y), the exporter's axes. That map is a proper rotation
    taking Blender +Z to game +Y, so a Blender yaw about +Z (counter-clockwise from above) is the same angle, same sign, about game +Y. The
    subject faces game +Z, the game's yaw 0. Every lit item's generator world anchor is checked against the converted local anchor placed by
    the converted position and yaw (the yaw sign's proof on real data); a mismatch stops the script.
  * Pieces and variants come from the manifest's models: the exporter's explicit "piece" and "variant" first (base models named by their
    material default: "white" for the paper and cyc, "unlit" for the lit pieces, "default" for the rest). Without them, a model with
    "variant_of" is a variant of that base model, its piece the base's file stem and its variant the rest of its own stem after "<piece>_"
    (ip_sweep_paper_black.mdl -> black), and a base model's variant "default".
  * Layout items name a variant; one the piece has no model for (a layout-only name such as white_toward_subject) falls back to the piece's
    base model with a printed note (with --strict it stops the script).
  * Light anchors: the generator's piece_light_anchors (piece-local Blender), else the first lit item's local anchor. Each lit item's colour
    temperature and relative intensity go on the item.
  * Room lift (ROOM_LIFT below): every item of a layout holding ip_room_floor is written 0.005 m higher in game Y, so the room's floor
    clears the zone's ground (z-fighting) and the layout keeps its own relative heights.
  * Variant groups (UI combos): DEFAULT_GROUPS below, or --groups FILE ([{"name": ..., "pieces": [...]}]). A group offers every variant its
    pieces have; one offering fewer than two is left out.

Only paths under bg/ffxiv/zzz_instantpose/studio/ are accepted.
"""

import argparse
import json
import math
import os
import shutil
import sys

PREFIX = "bg/ffxiv/zzz_instantpose/studio/"
ALLOWED = set("abcdefghijklmnopqrstuvwxyz0123456789_-./")
TOLERANCE = 2e-3

# The UI's variant combos: a name and the pieces it changes. "Lights" also takes every piece with a light anchor.
DEFAULT_GROUPS = [
    {"name": "Paper colour", "pieces": ["ip_sweep_paper", "ip_cyc"]},
    {"name": "Lights", "pieces": [], "lit_pieces": True},
]

# Game metres added to the height (game Y) of every item of a layout holding the room floor: its tiles are a plane at their origin, exactly
# the grounded y, so the zone's ground z-fights through them (in-game round, 2026-12-14). The whole layout goes up, so its own heights stay
# (the paper sheet 1.2 mm over the concrete) and the light anchors, piece-local, go with their pieces. Layouts without it stay at 0. Applied
# to the written position only; the anchor check uses the generator's.
ROOM_FLOOR = "ip_room_floor"
ROOM_LIFT = 0.005


def to_game(v):
    """A Blender vector in game space: (x, z, -y)."""
    x, y, z = (float(c) for c in v)
    return [x, z, -y]


def turn_y(v, degrees):
    """v turned about game +Y by degrees (right-handed), as System.Numerics' CreateFromAxisAngle(UnitY, a) turns it."""
    a = math.radians(degrees)
    x, y, z = v
    return [x * math.cos(a) + z * math.sin(a), y, -x * math.sin(a) + z * math.cos(a)]


def turn_z(v, degrees):
    """v turned about Blender +Z by degrees, counter-clockwise from above."""
    a = math.radians(degrees)
    x, y, z = v
    return [x * math.cos(a) - y * math.sin(a), x * math.sin(a) + y * math.cos(a), z]


def add(a, b):
    return [p + q for p, q in zip(a, b)]


def distance(a, b):
    return math.sqrt(sum((p - q) ** 2 for p, q in zip(a, b)))


def rounded(v):
    return [round(c, 5) + 0.0 for c in v]


def own(path, model=False):
    if not isinstance(path, str) or not path.startswith(PREFIX) or any(c not in ALLOWED for c in path):
        return False
    if any(part.strip(".") == "" for part in path.split("/")):
        return False
    return path.endswith(".mdl") if model else path.endswith((".mdl", ".mtrl", ".tex"))


def inside(relative):
    if not isinstance(relative, str) or not relative or ":" in relative or relative.startswith(("/", "\\")):
        return False
    return all(part not in ("", ".", "..") for part in relative.replace("\\", "/").split("/"))


def stem(path):
    return os.path.splitext(path.rsplit("/", 1)[-1])[0]


def pieces_from(manifest):
    """piece name -> {"variants": {variant: model game path}, "default": base variant}."""
    pieces = {}
    models = manifest.get("models", {})
    for path, info in models.items():
        if not own(path, model=True):
            raise SystemExit(f"model {path} isn't under {PREFIX}")
        base = info.get("variant_of")
        if base:
            piece = info.get("piece") or stem(base)
            name = stem(path)
            variant = info.get("variant") or (name[len(piece) + 1:] if name.startswith(piece + "_") else name)
        else:
            piece = info.get("piece") or stem(path)
            variant = info.get("variant") or "default"
        entry = pieces.setdefault(piece, {"variants": {}, "default": None})
        if variant in entry["variants"]:
            raise SystemExit(f"piece {piece} has two models for variant {variant}")
        entry["variants"][variant] = path
        if not base:
            entry["default"] = variant
    for piece, entry in pieces.items():
        if entry["default"] is None:
            entry["default"] = next(iter(entry["variants"]))
    return pieces


def anchor_from(blender, beam=None):
    if beam is None:
        beam = blender.get("beam_angle_deg")
    return {
        "Position": rounded(to_game(blender["position"])),
        "Direction": rounded(to_game(blender["direction"])),
        "BeamDegrees": float(beam if beam is not None else 90.0),
    }


def convert(manifest, layouts, groups_config=None, strict=False, log=print):
    files = {}
    for path, relative in manifest.get("files", {}).items():
        if not own(path):
            raise SystemExit(f"file {path} isn't under {PREFIX}")
        if not inside(relative):
            raise SystemExit(f"file {path} points outside the export folder: {relative}")
        files[path] = relative.replace("\\", "/")
    pieces = pieces_from(manifest)
    for entry in pieces.values():
        for path in entry["variants"].values():
            if path not in files:
                raise SystemExit(f"model {path} isn't in the manifest's files")

    anchors = {name: anchor_from(a) for name, a in layouts.get("piece_light_anchors", {}).items()}
    out_layouts = []
    problems = []
    for name, preset in layouts.get("presets", {}).items():
        items = []
        lift = ROOM_LIFT if any(item["piece"] == ROOM_FLOOR for item in preset.get("items", [])) else 0.0
        for item in preset.get("items", []):
            piece = item["piece"]
            if piece not in pieces:
                problems.append(f"layout {name}: piece {piece} isn't in the manifest")
                continue
            variant = item.get("variant") or pieces[piece]["default"]
            if variant not in pieces[piece]["variants"]:
                message = f"layout {name}: piece {piece} has no model for variant {variant} (has {sorted(pieces[piece]['variants'])})"
                if strict:
                    problems.append(message)
                    continue
                log(f"note: {message}; using {pieces[piece]['default']}")
                variant = pieces[piece]["default"]
            yaw = float(item.get("yaw_degrees", 0.0))
            scale = float(item.get("scale", 1.0))
            position = to_game(item["position"])
            out = {"Piece": piece, "Position": rounded(add(position, [0.0, lift, 0.0])), "YawDegrees": round(yaw, 4), "Scale": scale, "Variant": variant}
            light = item.get("light_anchor")
            if light:
                if piece not in anchors:
                    anchors[piece] = anchor_from({"position": light["local_position"], "direction": light["local_direction"]}, light.get("beam_angle_deg"))
                check_anchor(name, piece, position, yaw, scale, anchors[piece], light)
                out["Light"] = {"Kelvin": float(light.get("color_temp_k", 5600)), "Intensity": float(light.get("relative_intensity", 1.0))}
            items.append(out)
        out_layouts.append({"Name": name, "Description": preset.get("description", ""), "Items": items})
    if problems:
        raise SystemExit("the layouts don't match the manifest:\n  " + "\n  ".join(problems))

    out_pieces = []
    for name, entry in pieces.items():
        piece = {"Name": name, "Default": entry["default"], "Variants": entry["variants"]}
        if name in anchors:
            piece["Anchor"] = anchors[name]
        out_pieces.append(piece)

    out_groups = []
    for group in groups_config or DEFAULT_GROUPS:
        members = [p for p in group.get("pieces", []) if p in pieces]
        if group.get("lit_pieces"):
            members += [p for p in pieces if p in anchors and p not in members]
        options = []
        for member in members:
            for variant in pieces[member]["variants"]:
                if variant not in options:
                    options.append(variant)
        if len(members) == 0 or len(options) < 2:
            log(f"note: group {group['name']} left out ({len(options)} variants among {members})")
            continue
        out_groups.append({"Name": group["name"], "Pieces": members, "Options": options})

    return {"Version": 1, "Files": files, "Pieces": out_pieces, "Groups": out_groups, "Layouts": out_layouts}


def check_anchor(layout, piece, position, yaw, scale, anchor, light):
    """The generator's world anchor (Blender) must be the converted local anchor placed by the converted item: the yaw's sign on real data."""
    if "world_position" not in light:
        return
    placed = add(position, turn_y([c * scale for c in anchor["Position"]], yaw))
    expected = to_game(light["world_position"])
    if distance(placed, expected) > TOLERANCE:
        raise SystemExit(f"layout {layout}, {piece}: the anchor lands at {rounded(placed)}, the generator says {rounded(expected)} (axis or yaw mismatch)")
    if "world_direction" in light:
        aimed = turn_y(anchor["Direction"], yaw)
        if distance(aimed, to_game(light["world_direction"])) > TOLERANCE:
            raise SystemExit(f"layout {layout}, {piece}: the anchor's direction doesn't match the generator's (axis or yaw mismatch)")


def self_test():
    # A piece 2 m behind the subject (Blender +Y) is 2 m behind the game's yaw-0 facing (+Z).
    assert to_game([0, 2, 0]) == [0.0, 0.0, -2.0]
    assert to_game([0, -1, 0]) == [0.0, 0.0, 1.0]
    # A Blender yaw about +Z is the same yaw about game +Y: rotate-then-convert equals convert-then-rotate.
    for degrees in (0, 37.5, 90, 127.1, -160):
        for v in ([1, 0, 0], [0, 1, 0], [0.3, -0.7, 1.2]):
            assert distance(to_game(turn_z(v, degrees)), turn_y(to_game(v), degrees)) < 1e-9, (degrees, v)
    # The generator's Low-key fresnel (studio_r1 layouts.json): local anchor + position + yaw gives its world anchor.
    position = to_game([-2.05, -1.55, 0.0])
    anchor = anchor_from({"position": [0.0, -0.1473, 1.995], "direction": [0.0, -0.9563, -0.29237]}, 35)
    check_anchor("Low-key", "ip_fresnel", position, 127.1, 1.0, anchor,
                 {"world_position": [-1.9325, -1.4611, 1.995], "world_direction": [0.76273, 0.57685, -0.29237]})
    assert own(PREFIX + "bgparts/a.mdl", model=True) and not own("chara/monster/x.mdl") and not own(PREFIX + "../x.mdl")
    assert not own(PREFIX + "material/a.mtrl", model=True) and inside("bgparts/a.mdl") and not inside("../a.mdl")
    pieces = pieces_from({"models": {
        PREFIX + "bgparts/ip_sweep_paper.mdl": {"variant_of": None},
        PREFIX + "bgparts/ip_sweep_paper_black.mdl": {"variant_of": PREFIX + "bgparts/ip_sweep_paper.mdl"},
    }})
    assert pieces == {"ip_sweep_paper": {"variants": {"default": PREFIX + "bgparts/ip_sweep_paper.mdl", "black": PREFIX + "bgparts/ip_sweep_paper_black.mdl"},
                                         "default": "default"}}, pieces
    # The exporter's explicit names win: a lit piece's base is "unlit".
    lamp, lit = PREFIX + "bgparts/ip_fresnel.mdl", PREFIX + "bgparts/ip_fresnel_lit.mdl"
    manifest = {"files": {lamp: "bgparts/ip_fresnel.mdl", lit: "bgparts/ip_fresnel_lit.mdl"},
                "models": {lamp: {"variant_of": None, "piece": "ip_fresnel", "variant": "unlit"},
                           lit: {"variant_of": lamp, "piece": "ip_fresnel", "variant": "lit"}}}
    assert pieces_from(manifest) == {"ip_fresnel": {"variants": {"unlit": lamp, "lit": lit}, "default": "unlit"}}
    # An item anchor with no beam (null) takes 90 degrees; a layout-only variant falls back to the base with a note, or stops with strict.
    item = {"piece": "ip_fresnel", "position": [0, 0, 0], "yaw_degrees": 0, "variant": "lit",
            "light_anchor": {"local_position": [0, 0, 1], "local_direction": [0, -1, 0], "beam_angle_deg": None}}
    odd = {"piece": "ip_fresnel", "position": [0, 1, 0], "variant": "white_toward_subject"}
    notes = []
    catalog = convert(manifest, {"presets": {"A": {"items": [item, odd]}}}, [{"name": "Lights", "pieces": ["ip_fresnel"]}], log=notes.append)
    assert catalog["Pieces"][0]["Anchor"]["BeamDegrees"] == 90.0 and catalog["Layouts"][0]["Items"][1]["Variant"] == "unlit" and len(notes) == 1, notes
    try:
        convert(manifest, {"presets": {"A": {"items": [odd]}}}, [], strict=True, log=notes.append)
        raise AssertionError("strict took a variant with no model")
    except SystemExit:
        pass
    # A layout with a room floor is lifted whole, the floor and every other item alike; one without stays on the ground.
    floor = PREFIX + "bgparts/ip_room_floor.mdl"
    manifest["files"][floor] = "bgparts/ip_room_floor.mdl"
    manifest["models"][floor] = {"variant_of": None}
    tiles = convert(manifest, {"presets": {"Room": {"items": [{"piece": "ip_room_floor", "position": [2.4, 2.3, 0.0]}, item]},
                                           "Open": {"items": [item]}}}, [], log=notes.append)
    room, open_ = tiles["Layouts"]
    assert room["Items"][0]["Position"] == [2.4, 0.005, -2.3] and room["Items"][1]["Position"] == [0.0, 0.005, 0.0], room
    assert open_["Items"][0]["Position"] == [0.0, 0.0, 0.0], open_
    print("make_catalog self-test passed")


def main():
    parser = argparse.ArgumentParser(description=__doc__.split("\n", 1)[0])
    parser.add_argument("manifest", nargs="?")
    parser.add_argument("layouts", nargs="?")
    parser.add_argument("-o", "--out", help="the catalog folder, InstantPose/Resources/Studio")
    parser.add_argument("--groups", help="a JSON list of {name, pieces[, lit_pieces]} replacing the default variant groups")
    parser.add_argument("--no-copy", action="store_true", help="write studio.json only, copy no files")
    parser.add_argument("--strict", action="store_true", help="a layout variant with no model stops the script (else it falls back to the piece's base, with a note)")
    parser.add_argument("--self-test", action="store_true")
    args = parser.parse_args()
    if args.self_test:
        self_test()
        return
    if not (args.manifest and args.layouts and args.out):
        parser.error("give MANIFEST, LAYOUTS and -o OUT")
    with open(args.manifest, encoding="utf-8") as f:
        manifest = json.load(f)
    with open(args.layouts, encoding="utf-8") as f:
        layouts = json.load(f)
    groups = None
    if args.groups:
        with open(args.groups, encoding="utf-8") as f:
            groups = json.load(f)
    catalog = convert(manifest, layouts, groups, args.strict)
    os.makedirs(args.out, exist_ok=True)
    with open(os.path.join(args.out, "studio.json"), "w", encoding="utf-8", newline="\n") as f:
        json.dump(catalog, f, indent=1, ensure_ascii=False)
        f.write("\n")
    copied = 0
    if not args.no_copy:
        source = os.path.dirname(os.path.abspath(args.manifest))
        for relative in catalog["Files"].values():
            target = os.path.join(args.out, "files", *relative.split("/"))
            os.makedirs(os.path.dirname(target), exist_ok=True)
            shutil.copy2(os.path.join(source, *relative.split("/")), target)
            copied += 1
    print(f"studio.json: {len(catalog['Pieces'])} pieces, {len(catalog['Groups'])} groups, {len(catalog['Layouts'])} layouts; {copied} files copied")


if __name__ == "__main__":
    sys.exit(main())
