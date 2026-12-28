"""The named expressions Instant Pose ships (InstantPose/Resources/Data/NamedFaces.json), from Slappy & Grabby's captured faces.

usage: python make_named_faces.py <Slappy & Grabby's source folder> <out.json>
Source: https://github.com/CandyAppleUwU/SlappyGrabby (GPL-3.0), commit 7d3eb72. source/IdleFacePoses.cs holds 33 of the game's own
expressions, captured on a female Miqo'te, each face bone's change from its rest pose under its parent (move, turn on the right of the rest
turn, size). The rest pose of the bones below a sized bone comes from the tests' face skeleton (InstantPose.Tests/Fixtures).

The mixes follow the recipes of source/IdleExpressions.cs (Add, Mood, IdleLips), each eyes, brows, cheeks and mouth from one face. Those lean on
faces of the plugin's other styles (FacePoses.cs) here and there. In the original 57 each such region takes the captured face
nearest to it instead, scaled to fit, as measured over the region's bones:
  FaceCalm: Alert (the same capture). FaceGasp: Surprised x 0.95 (the same). FaceWorried: Worried (the same). FaceRelaxed: next to nothing, a
  touch of Reflect on the lids. FaceSmile: cheeks Beam x 0.82. FaceSmirk: eyes Sad x 0.7, cheeks Grin x 0.53. FaceGiverSmile: eyes Worried.
  FaceGiverFocus: eyes Ouch x 0.87, brows Annoyed. FaceGiverLidded: eyes Reflect, less closed. FaceWince: cheeks Worried.
  FaceSmirk with FaceGiverStrain ("worried"): brows Apologetic x 1.2.
The faces are stills, so nothing eases toward rest and nothing moves.
Eight additional styles use the paired poses of ExpressionPreviews.cs and FacePoses.cs at ad3be748. The two endpoints
share a bone list, with neutral entries for bones used at one end only. Include the separate tongue layer on Ahegao.

One conversion: Slappy & Grabby composes a bone's size and place with its parent's size, as the game's animations do; Instant Pose scales a
bone alone. The bones under a sized parent (the inner brow ridges, under the brow ridges) get the parent's size worked into their own.
"""
import json
import math
import os
import re
import sys

IDENTITY = ((0.0, 0.0, 0.0), (0.0, 0.0, 0.0, 1.0), (1.0, 1.0, 1.0))
# Left as the game has them: where the eyes look, the iris, the head and the face's root.
KEPT = ('j_kao', 'j_f_face', 'j_f_eye_l', 'j_f_eye_r', 'j_f_irisprm_l', 'j_f_irisprm_r')


def read_faces(folder, filename='IdleFacePoses.cs'):
    bone = re.compile(r'new\("([^"]+)", new\(([^)]*)\), new\(([^)]*)\), new\(([^)]*)\)\)')
    numbers = lambda text: tuple(float(part.strip().rstrip('f')) for part in text.split(','))
    faces, face = {}, None
    with open(os.path.join(folder, filename), encoding='utf-8-sig') as source:
        for line in source:
            if head := re.search(r'FaceDelta\[\] (\w+)(?:\(\)| = \{)', line):
                face = faces.setdefault(head.group(1), {})
            if (found := bone.search(line)) and face is not None:
                name, move, turn, size = found.groups()
                face[name] = (numbers(move), normal(numbers(turn)), numbers(size))
    return faces


def normal(q):
    length = math.sqrt(sum(x * x for x in q))
    q = tuple(x / length for x in q)
    return q if q[3] >= 0 else tuple(-x for x in q)


def multiply(a, b):
    ax, ay, az, aw = a
    bx, by, bz, bw = b
    return (aw * bx + ax * bw + ay * bz - az * by, aw * by - ax * bz + ay * bw + az * bx, aw * bz + ax * by - ay * bx + az * bw,
            aw * bw - ax * bx - ay * by - az * bz)


def power(q, k):
    """The turn k times as far (Slerp from identity)."""
    q = normal(q)
    sine = math.sqrt(sum(x * x for x in q[:3]))
    if sine < 1e-9:
        return (0.0, 0.0, 0.0, 1.0)
    angle = math.atan2(sine, q[3]) * k
    return tuple(x * math.sin(angle) / sine for x in q[:3]) + (math.cos(angle),)


def region(bone):
    """IdleExpressions' regions (ExpressionPreviews.PreviewRegion over ExpressionStyles.FacePart)."""
    if bone in ('j_f_ago', 'j_ago', 'j_f_dago') or any(part in bone for part in ('ulip', 'uslip', 'umlip', 'dlip', 'dslip', 'dmlip')):
        return 'mouth'
    if bone.startswith('j_f_eye') or 'mab' in bone:
        return 'eyes'
    return 'brows' if 'mayu' in bone or 'miken' in bone else 'cheeks'


def mix(*parts):
    """ExpressionStyles.MixFace: each face's changes taken that far and added up."""
    out = {}
    for face, weight in parts:
        for bone, (move, turn, size) in face.items():
            was = out.get(bone, IDENTITY)
            out[bone] = (tuple(a + b * weight for a, b in zip(was[0], move)), normal(multiply(power(turn, weight), was[1])),
                         tuple(a + (b - 1) * weight for a, b in zip(was[2], size)))
    return out


def part(face, wanted):
    return {bone: change for bone, change in face.items() if region(bone) == wanted}


def lips(left, right=None, purse=0.0):
    """IdleExpressions.IdleLips: a closed mouth's curve, the upper and lower lip together, the corners farthest."""
    right = left if right is None else right
    out = {}
    for side, curve, inward in (('l', left, 1), ('r', right, -1)):
        for name, height, push, pinch in (('lip_01', .7, 3.2, .4), ('mlip_01', 2.4, 2.1, 1.8), ('slip', 5, .65, 3.1)):
            move = (.001 * push * purse, .001 * height * curve, .001 * inward * pinch * purse)
            for lip in 'ud':
                out[f'j_f_{lip}{name}_{side}'] = (move, IDENTITY[1], IDENTITY[2])
    return out


def detail(name, forward, lift, spread):
    return {f'j_f_{name}_l': ((forward, lift, -spread), *IDENTITY[1:]), f'j_f_{name}_r': ((forward, lift, spread), *IDENTITY[1:])}


def make(faces):
    f = faces
    split = lambda left, right: {**{b: c for b, c in left.items() if not b.endswith('_r')}, **{b: c for b, c in right.items() if b.endswith('_r')}}
    opened = lambda amount, smile=0.0: mix((part(f['Surprised'], 'mouth'), .95 * amount), (lips(smile), 1))
    raised, skeptical = split(f['Surprised'], f['Annoyed']), split(f['Annoyed'], f['Surprised'])
    puff = mix((detail('dhoho', .004, .001, .005), 1), (detail('hoho', .003, 0, .003), 1))
    rest = {}
    calm, worry, tilted = (f['Alert'], 1), (f['Worried'], 1), (f['Apologetic'], 1.2)
    smiling, smirking = (f['Beam'], .82), (f['Grin'], .53)
    captured = [
        ('Alert', 'Alert'), ('Amazed', 'Amazed'), ('Angry', 'Angry'), ('Annoyed', 'Annoyed'), ('Apologetic', 'Apologetic'), ('Beam', 'Beam'),
        ('BigGrin', 'Big grin'), ('Concentrate', 'Concentrate'), ('Confused', 'Confused'), ('Content', 'Content'), ('Endure', 'Endure'),
        ('FakeSmile', 'Fake smile'), ('Furrow', 'Furrow'), ('Grin', 'Grin'), ('Laugh', 'Laugh'), ('Ouch', 'Ouch'), ('Ponder', 'Ponder'),
        ('PuckerUp', 'Pucker up'), ('Reflect', 'Reflect'), ('Sad', 'Sad'), ('Scared', 'Scared'), ('Scoff', 'Scoff'), ('ShutEyes', 'Shut eyes'),
        ('Simper', 'Simper'), ('Smile', 'Smile'), ('Smirk', 'Smirk'), ('Sneer', 'Sneer'), ('Stunned', 'Stunned'), ('Surprised', 'Surprised'),
        ('Taunt', 'Taunt'), ('WinkLeft', 'Wink (left)'), ('WinkRight', 'Wink (right)'), ('Worried', 'Worried'),
    ]
    # Name, eyes, brows and cheeks as (face, how far), mouth.
    mixed = [
        ('Bored', (f['Reflect'], .55), calm, (rest, 1), lips(-.1, -.23)),
        ('Cheek puff', (f['Ouch'], .87), (f['Surprised'], .95), (puff, 1), lips(.02, purse=.85)),
        ('Cocky', (f['Ouch'], .87), (skeptical, 1), smirking, f['Taunt']),
        ('Crazy', (f['Scared'], 1), (raised, 1), (f['Laugh'], 1), f['BigGrin']),
        ('Disappointed', (f['Reflect'], .18), (f['Sad'], 1), worry, lips(-.67)),
        ('Disgusted', (f['Sneer'], 1), (f['Furrow'], 1), (f['Sneer'], 1), f['Sneer']),
        ('Embarrassed', worry, (f['Apologetic'], 1), smiling, lips(.38, purse=.25)),
        ('Excited', (f['Scared'], .7), (f['Surprised'], .84), (f['Beam'], .64), opened(.23, .9)),
        ('Eyebrow raise', calm, (split(f['Surprised'], f['Concentrate']), 1), smirking, lips(.32, -.06)),
        ('Flustered', (f['Confused'], 1), tilted, smiling, lips(.59, .26, .12)),
        ('Holding back laughter', worry, (raised, 1), (f['Laugh'], 1), lips(.94, purse=.31)),
        ('Judging', (f['Annoyed'], 1), (skeptical, 1), (rest, 1), lips(-.31, -.08)),
        # Reflect's eyes are shut, which would be Reflect again.
        ('Lost in thought', (f['Reflect'], .35), (f['Ponder'], 1), (rest, 1), lips(.06, purse=.15)),
        ('Mischievous', (f['Sad'], .7), (raised, 1), smiling, lips(.92, .19)),
        ('Puppy eyes', (f['Amazed'], 1), worry, worry, lips(-.54, purse=.6)),
        ('Sleepy', (f['Reflect'], .7), (f['Apologetic'], .23), (rest, 1), lips(.04)),
        ('Smitten', worry, tilted, smiling, lips(.73, purse=.13)),
        ('Sulking', (f['Annoyed'], 1), (f['Furrow'], 1), (puff, 1), lips(-.69, purse=.68)),
        ('Suspicious', (f['Furrow'], 1), (f['Concentrate'], 1), worry, lips(-.2, purse=.17)),
        ('Teasing', worry, (skeptical, 1), smiling, lips(.18, .89)),
        ('Unimpressed', (f['Reflect'], .45), (f['Annoyed'], 1), calm, lips(-.13)),
        ('Very sleepy', (f['Reflect'], .88), (f['Worried'], .65), (rest, 1), lips(-.1)),
        ('Warm smile', (f['Smile'], .8), (f['Alert'], .82), (f['Beam'], .66), lips(.9)),
        ('Whistling', calm, (f['Surprised'], .95), (puff, 1), mix((part(f['PuckerUp'], 'mouth'), .83), (opened(.14), 1))),
    ]
    made = [(name, dict(f[key])) for key, name in captured]
    for name, eyes, brows, cheeks, mouth in mixed:
        made.append((name, mix(*((part(face, wanted), weight) for wanted, (face, weight) in (('eyes', eyes), ('brows', brows), ('cheeks', cheeks))),
                               (part(mouth, 'mouth'), 1))))
    return sorted(made)


def alone(face, rig):
    """Each bone's size worked into the bones below it, which Instant Pose doesn't scale along."""
    by = {bone['name']: bone for bone in rig}
    out = {}
    for bone, (move, turn, size) in face.items():
        above, parent = [1.0, 1.0, 1.0], by[bone]['parent']
        while parent >= 0:
            above = [a * b for a, b in zip(above, face.get(rig[parent]['name'], IDENTITY)[2])]
            parent = rig[parent]['parent']
        if above != [1.0, 1.0, 1.0]:
            rest = by[bone]['local'][:3]
            move = tuple((r + m) * a - r for r, m, a in zip(rest, move, above))
            size = tuple(s * a for s, a in zip(size, above))
        out[bone] = (move, turn, size)
    # A bone the face leaves alone still takes its parent's size there.
    for name, bone in by.items():
        if name not in face and any(rig[p]['name'] in face and face[rig[p]['name']][2] != (1.0, 1.0, 1.0) for p in [bone['parent']] if p >= 0):
            raise SystemExit(f'{name} hangs under a sized bone and has no change of its own.')
    return out


def styles(folder):
    faces = read_faces(folder, 'FacePoses.cs')
    with open(os.path.join(folder, 'ExpressionPreviews.cs'), encoding='utf-8-sig') as source:
        pairs = re.findall(r'Add\(\d+, "([^"]+)",\s*Pose\(([^)]+)\),\s*Pose\(([^)]+)\)', source.read())
    if len(pairs) != 8:
        raise SystemExit(f'Expected eight style pairs, got {len(pairs)}.')

    def pose(name, recipe):
        args = recipe.split(', ')
        weights = {key: float(value.rstrip('f')) for key, value in (arg.split(': ') for arg in args[4:])}
        parts = [('mouth', 'lips'), ('eyes', 'lids'), ('brows', 'brow'), ('cheeks', 'cheek')]
        result = mix(*((part(faces[key], group), weights.get(weight, 1)) for key, (group, weight) in zip(args, parts)))
        result = {k: v for k, v in result.items() if not k.startswith('j_f_eyepuru')}
        # Eye direction is intentional only for the two rolls. Drop capture noise in the eye positions.
        if 'roll' in weights:
            for eye in ('j_f_eye_l', 'j_f_eye_r'):
                result[eye] = (IDENTITY[0], power(faces['FaceAhegao'][eye][1], weights['roll']), IDENTITY[2])
        if name == 'Ahegao':
            result.update((k, v) for k, v in faces['FaceAhegao'].items() if k.startswith('j_f_bero'))
        return result

    for name, base, accent in pairs:
        yield name + ' (Slappy)', pose(name, base), pose(name, accent)


def main():
    folder, target = sys.argv[1:3]
    here = os.path.dirname(os.path.abspath(__file__))
    with open(os.path.join(here, '..', 'InstantPose.Tests', 'Fixtures', 'miqote-f-face-rig.json'), encoding='utf-8') as fixture:
        rig = json.load(fixture)['bones']
    faces = read_faces(folder)
    if len(faces) != 33:
        raise SystemExit(f'{len(faces)} faces read, not 33.')
    def encode(face, paired=False):
        bones = {}
        for bone, (move, turn, size) in sorted(alone(face, rig).items()):
            if bone in KEPT and not (paired and bone in ('j_f_eye_l', 'j_f_eye_r')):
                raise SystemExit(f'Unexpected change to {bone}.')
            values = [round(x, 6) + 0.0 for x in (*move, *turn, *size)]
            if values != [0, 0, 0, 0, 0, 0, 1, 1, 1, 1]:
                bones[bone] = [int(x) if x == int(x) else x for x in values]
        return bones

    rows = []
    for name, face, accent in sorted([(name, face, None) for name, face in make(faces)] + list(styles(folder))):
        key = re.sub(r'[^a-z]+', '-', name.lower()).strip('-')
        row = dict(Id=key, Name=name, Bones=encode(face, accent is not None))
        if accent is not None:
            row['Accent'] = encode(accent, True)
            for bone in row['Bones'].keys() | row['Accent'].keys():
                for endpoint in ('Bones', 'Accent'):
                    row[endpoint].setdefault(bone, [0, 0, 0, 0, 0, 0, 1, 1, 1, 1])
            for endpoint in ('Bones', 'Accent'):
                row[endpoint] = dict(sorted(row[endpoint].items()))
        rows.append(json.dumps(row, separators=(',', ':')))
    with open(target, 'w', newline='\n', encoding='utf-8') as out:
        out.write('{"Version":1,"Faces":[\n' + ',\n'.join(rows) + '\n]}\n')
    print(len(rows), 'faces,', os.path.getsize(target), 'bytes')


main()
