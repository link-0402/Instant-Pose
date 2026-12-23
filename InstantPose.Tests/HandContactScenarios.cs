using System.Diagnostics;
using System.Numerics;
using InstantPose.Posing;
using InstantPose.Posing.Contact;
using InstantPose.Tests.Support;

namespace InstantPose.Tests;

/// <summary>
/// H2's hand contact (<see cref="HandContactDrag"/>) on a synthetic body surface: a capsule torso, a seated thigh, a partner's shoulder and a
/// wall, posed with the IK tests' body given whole hands. The palm's gap and facing, the fingers, the wrist's range, the slide toward the
/// shoulder, the out-of-reach rule, locks, both hands, one undo step and the quick solve's time.
/// </summary>
internal static class HandContactScenarios
{
    public static void Run()
    {
        Scenarios.Run(PalmFromBones);
        Scenarios.Run(SettlesOnTheChest);
        Scenarios.Run(SettlesOnTheThigh);
        Scenarios.Run(SettlesOnAPartnersShoulder);
        Scenarios.Run(FitSetsTheGap);
        Scenarios.Run(SlidesIntoReach);
        Scenarios.Run(OutOfReachStaysAsDragged);
        Scenarios.Run(NothingNearLeavesTheDrag);
        Scenarios.Run(LockedFingersKeepTheirPose);
        Scenarios.Run(WholeArmSettles);
        Scenarios.Run(ContactKeepsAWayOfItsOwn);
        Scenarios.Run(ThePalmKeepsItsTurn);
        Scenarios.Run(LetGoTheHandGoesThere);
        Scenarios.Run(OneUndoStep);
        Scenarios.Run(QuickSolveTime);
        Scenarios.Run(BoxAndModifier);
        Scenarios.Run(SettlesThroughABodyGaze);
        Scenarios.Run(DrawnOffsetIsTakenOff);
        Scenarios.Run(WholeArmLeansOnlyForAPartner);
        Scenarios.Run(MirrorTwinGetsThePlainDrag);
        Scenarios.Run(LetGoTheTwinGoesAlong);
        Scenarios.Run(LockedTwinKeepsItsMirrorWhenTheBackLeans);
        Scenarios.Run(DeepInsideReadsInside);
    }

    internal static readonly Vector3 OnChest = new(0.06f, 1.25f, 0.145f);

    // The IK tests' body (IkScenarios): x left, y up, z forward.
    static readonly (string Name, string? Parent, Vector3 At)[] Body =
    [
        ("n_root", null, Vector3.Zero),
        ("n_hara", "n_root", new(0, 1.0f, 0)),
        ("j_kosi", "n_hara", new(0, 1.0f, 0)),
        ("j_asi_a_l", "j_kosi", new(0.1f, 0.95f, 0)),
        ("j_asi_b_l", "j_asi_a_l", new(0.1f, 0.52f, 0.03f)),
        ("j_asi_c_l", "j_asi_b_l", new(0.1f, 0.3f, 0.01f)),
        ("j_asi_d_l", "j_asi_c_l", new(0.1f, 0.08f, 0)),
        ("j_asi_a_r", "j_kosi", new(-0.1f, 0.95f, 0)),
        ("j_asi_b_r", "j_asi_a_r", new(-0.1f, 0.52f, 0.03f)),
        ("j_asi_c_r", "j_asi_b_r", new(-0.1f, 0.3f, 0.01f)),
        ("j_asi_d_r", "j_asi_c_r", new(-0.1f, 0.08f, 0)),
        ("j_sebo_a", "n_hara", new(0, 1.05f, 0)),
        ("j_sebo_b", "j_sebo_a", new(0, 1.2f, 0)),
        ("j_sebo_c", "j_sebo_b", new(0, 1.35f, 0)),
        ("j_kubi", "j_sebo_c", new(0, 1.5f, 0)),
        ("j_kao", "j_kubi", new(0, 1.58f, 0)),
        ("j_sako_l", "j_sebo_c", new(0.05f, 1.45f, 0)),
        ("j_ude_a_l", "j_sako_l", new(0.18f, 1.45f, 0)),
        ("j_ude_b_l", "j_ude_a_l", new(0.35f, 1.25f, -0.03f)),
        ("j_te_l", "j_ude_b_l", new(0.5f, 1.08f, 0.02f)),
        ("n_hte_l", "j_ude_b_l", new(0.48f, 1.1f, 0.02f)),
        ("j_sako_r", "j_sebo_c", new(-0.05f, 1.45f, 0)),
        ("j_ude_a_r", "j_sako_r", new(-0.18f, 1.45f, 0)),
        ("j_ude_b_r", "j_ude_a_r", new(-0.35f, 1.25f, -0.03f)),
        ("j_te_r", "j_ude_b_r", new(-0.5f, 1.08f, 0.02f)),
        ("n_hte_r", "j_ude_b_r", new(-0.48f, 1.1f, 0.02f)),
    ];

    static readonly PartialKey Key = new(201, SkeletonSlot.Body, 0);

    internal sealed record Rig(PartialSkeleton Partial, SkeletonDescription Skeleton, MotionTransform[] Pose, Func<string, int> At);

    /// <summary>
    /// The body with whole hands, each hanging along its forearm with the palm facing in: four fingers of a, b and the iv_*_c tip (index toward
    /// the front), a thumb of a and b. Each hand bone's X runs along it and its Z is the palm normal crossed with that, so a finger curls toward
    /// the palm about -Z, inside the joint-limit rows as the game's fingers are.
    /// </summary>
    internal static Rig Build()
    {
        var bones = Body.Select(bone => (bone.Name, bone.Parent, bone.At)).ToList();
        var frames = new Dictionary<string, (Vector3 Along, Vector3 Palm)>();
        foreach (var sx in new[] { 1f, -1f })
        {
            var side = sx > 0 ? "_l" : "_r";
            var wrist = new Vector3(0.5f * sx, 1.08f, 0.02f);
            var d = Vector3.Normalize(wrist - new Vector3(0.35f * sx, 1.25f, -0.03f));
            var inward = new Vector3(-sx, 0, 0);
            var p = Vector3.Normalize(inward - Vector3.Dot(inward, d) * d);
            var a = Vector3.Normalize(Vector3.UnitZ - Vector3.Dot(Vector3.UnitZ, d) * d - Vector3.Dot(Vector3.UnitZ, p) * p);
            frames["j_te" + side] = (d, p);
            foreach (var (finger, across, length) in new[] { ("hito", 0.03f, 0.045f), ("naka", 0.01f, 0.05f), ("kusu", -0.01f, 0.045f), ("ko", -0.03f, 0.035f) })
            {
                var root = wrist + d * 0.085f + a * across;
                bones.Add(($"j_{finger}_a{side}", "j_te" + side, root));
                bones.Add(($"j_{finger}_b{side}", $"j_{finger}_a{side}", root + d * length));
                bones.Add(($"iv_{finger}_c{side}", $"j_{finger}_b{side}", root + d * (length + 0.025f)));
                foreach (var name in new[] { $"j_{finger}_a{side}", $"j_{finger}_b{side}", $"iv_{finger}_c{side}" })
                    frames[name] = (d, p);
            }
            var thumb = Vector3.Normalize(d + a * 0.8f);
            var thumbRoot = wrist + d * 0.03f + a * 0.03f;
            bones.Add(("j_oya_a" + side, "j_te" + side, thumbRoot));
            bones.Add(("j_oya_b" + side, "j_oya_a" + side, thumbRoot + thumb * 0.035f));
            frames["j_oya_a" + side] = frames["j_oya_b" + side] = (thumb, p);
        }
        var names = bones.Select(bone => bone.Name).ToArray();
        var parents = bones.Select(bone => (short)(bone.Parent == null ? -1 : Array.IndexOf(names, bone.Parent))).ToArray();
        var rest = new MotionTransform[names.Length];
        for (var b = 0; b < names.Length; b++)
        {
            var child = Array.FindIndex(parents, parent => parent == b);
            var rotation = frames.TryGetValue(names[b], out var frame) ? Frame(frame.Along, frame.Palm)
                : child >= 0 && bones[child].At != bones[b].At ? Along(bones[child].At - bones[b].At)
                : parents[b] >= 0 ? rest[parents[b]].Rotation : Quaternion.Identity;
            rest[b] = new MotionTransform(bones[b].At, rotation, Vector3.One);
        }
        var reference = new MotionTransform[names.Length];
        for (var b = 0; b < names.Length; b++)
            reference[b] = parents[b] < 0 ? rest[b] : MotionMath.Relative(rest[parents[b]], rest[b]);
        var partial = PartialSkeleton.Build(0, new PartialIdentity(1, 0x100, names.Length), "body.sklb", names, parents, -1, -1, reference);
        var skeleton = partial.Description!;
        var pose = skeleton.RestModel();
        Assertions.Require(Enumerable.Range(0, rest.Length).All(b => Vector3.Distance(pose[b].Position, rest[b].Position) < 1e-4f), "the hands' rest model is as built");
        return new Rig(partial, skeleton, pose, name => partial.IndexOf(name));
    }

    static Quaternion Along(Vector3 direction)
    {
        var d = Vector3.Normalize(direction);
        var dot = Vector3.Dot(Vector3.UnitX, d);
        return dot < -0.9999f ? Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI) : Quaternion.Normalize(new Quaternion(Vector3.Cross(Vector3.UnitX, d), 1 + dot));
    }

    // X along the bone, Z the palm normal crossed with it, Y their cross.
    static Quaternion Frame(Vector3 along, Vector3 palm)
    {
        var x = Vector3.Normalize(along);
        var z = Vector3.Normalize(Vector3.Cross(palm, x));
        var y = Vector3.Cross(z, x);
        return Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(new Matrix4x4(x.X, x.Y, x.Z, 0, y.X, y.Y, y.Z, 0, z.X, z.Y, z.Z, 0, 0, 0, 0, 1)));
    }

    // ---- Surfaces ----

    internal sealed record Mesh(Vector3[] Positions, Vector3[] Normals, int[] Triangles);

    /// <summary>Rings of <paramref name="segments"/> corners, each ring a centre, the normal's share along the axis and out from it.</summary>
    static Mesh Rings(Vector3 axis, IReadOnlyList<(Vector3 Centre, float Along, float Out)> rings, float radius, int segments = 48)
    {
        var u = Vector3.Normalize(axis);
        var v = Vector3.Normalize(Vector3.Cross(u, MathF.Abs(u.Y) < 0.9f ? Vector3.UnitY : Vector3.UnitX));
        var w = Vector3.Cross(u, v);
        var positions = new List<Vector3>();
        var normals = new List<Vector3>();
        foreach (var (centre, along, outward) in rings)
            for (var s = 0; s < segments; s++)
            {
                var angle = 2 * MathF.PI * s / segments;
                var normal = u * along + (v * MathF.Cos(angle) + w * MathF.Sin(angle)) * outward;
                positions.Add(centre + normal * radius);
                normals.Add(normal);
            }
        var triangles = new List<int>();
        for (var r = 0; r + 1 < rings.Count; r++)
            for (var s = 0; s < segments; s++)
            {
                int a = r * segments + s, b = r * segments + (s + 1) % segments, c = a + segments, d = b + segments;
                triangles.AddRange([a, c, b, b, c, d]);
            }
        return new Mesh([.. positions], [.. normals], [.. triangles]);
    }

    internal static Mesh Capsule(Vector3 from, Vector3 to, float radius)
    {
        const int cap = 8, length = 24;
        var rings = new List<(Vector3, float, float)>();
        for (var i = 0; i <= cap; i++)
            rings.Add((from, MathF.Sin(MathF.PI / 2 * 0.95f * (i / (float)cap - 1)), MathF.Cos(MathF.PI / 2 * 0.95f * (i / (float)cap - 1))));
        for (var i = 1; i < length; i++)
            rings.Add((from + (to - from) * i / length, 0, 1));
        for (var i = 0; i <= cap; i++)
            rings.Add((to, MathF.Sin(MathF.PI / 2 * 0.95f * i / cap), MathF.Cos(MathF.PI / 2 * 0.95f * i / cap)));
        return Rings(to - from, rings, radius);
    }

    internal static Mesh Sphere(Vector3 centre, float radius)
    {
        const int count = 24;
        var rings = new List<(Vector3, float, float)>();
        for (var r = 0; r < count; r++)
        {
            var latitude = -MathF.PI / 2 * 0.95f + MathF.PI * 0.95f * r / (count - 1);
            rings.Add((centre, MathF.Sin(latitude), MathF.Cos(latitude)));
        }
        return Rings(Vector3.UnitY, rings, radius);
    }

    /// <summary>A flat sheet at z = <paramref name="z"/> facing back toward the body (-z), 2 cm squares over x -0.1..0.7, y 0.8..1.7.</summary>
    static Mesh Wall(float z)
    {
        const int across = 40, up = 45;
        var positions = new List<Vector3>();
        for (var x = 0; x <= across; x++)
            for (var y = 0; y <= up; y++)
                positions.Add(new Vector3(-0.1f + x * 0.02f, 0.8f + y * 0.02f, z));
        var triangles = new List<int>();
        for (var x = 0; x < across; x++)
            for (var y = 0; y < up; y++)
            {
                int a = x * (up + 1) + y, b = a + 1, c = a + up + 1, d = c + 1;
                triangles.AddRange([a, b, c, b, d, c]);
            }
        return new Mesh([.. positions], [.. Enumerable.Repeat(-Vector3.UnitZ, positions.Count)], [.. triangles]);
    }

    internal static Mesh Torso => Capsule(new Vector3(0, 0.98f, 0), new Vector3(0, 1.38f, 0), 0.13f);

    /// <summary>The meshes as one surface, each on its actor (0 the posed one, object 200; 1 a partner, object 201).</summary>
    internal static BodySurface Surface(params (Mesh Mesh, int Actor)[] shells)
    {
        var positions = new List<Vector3>();
        var normals = new List<Vector3>();
        var triangles = new List<int>();
        var actor = new List<int>();
        foreach (var (mesh, owner) in shells)
        {
            var offset = positions.Count;
            positions.AddRange(mesh.Positions);
            normals.AddRange(mesh.Normals);
            triangles.AddRange(mesh.Triangles.Select(corner => corner + offset));
            actor.AddRange(Enumerable.Repeat(owner, mesh.Triangles.Length / 3));
        }
        return new BodySurface([.. positions], [.. normals], [.. triangles], [.. actor], new bool[actor.Count], Enumerable.Repeat(-1, positions.Count).ToArray(), [],
            [200, 201]);
    }

    // ---- Helpers ----

    /// <summary>A hand's drag with contact on <paramref name="surface"/> seen through <paramref name="world"/> (identity), the posed actor object 200.</summary>
    static (HandContactDrag Contact, IkDrag Drag) Contact(Rig rig, string hand, BodySurface? surface, DragHolds? holds = null, Func<int, bool>? locked = null,
        Matrix4x4? world = null, LinkIk.Posing.DrawnPose? drawn = null)
    {
        var at = rig.At(hand);
        var drag = new IkDrag(rig.Skeleton, at, [at], [hand], holds ?? new DragHolds(), true, false, locked);
        var contact = ContactDrags.For(rig.Skeleton, at, drag, locked);
        Assertions.Require(contact != null, $"{hand}'s drag has hand contact");
        // What the solve finds is checked here, not how fast: on a busy CPU the plugin's limits cut its search short, and checks failed at random.
        (contact!.FullBudget, contact.LiftBudget, contact.OtherBudget) = (2000, 1000, 1000);
        contact!.Surface = surface != null ? new ContactSurface(surface, world ?? Matrix4x4.Identity) : null;
        contact.OwnActor = 200;
        if (drawn != null)
            contact.Draw(drawn);
        return (contact, drag);
    }

    /// <summary>A mesh moved by <paramref name="matrix"/> (row vectors).</summary>
    internal static Mesh Moved(Mesh mesh, Matrix4x4 matrix) => new([.. mesh.Positions.Select(point => Vector3.Transform(point, matrix))],
        [.. mesh.Normals.Select(normal => Vector3.Normalize(Vector3.TransformNormal(normal, matrix)))], mesh.Triangles);

    /// <summary>The chest's local turns where the drag began against <paramref name="pose"/>'s, the most of the three back bones, degrees.</summary>
    internal static float Lean(Rig rig, MotionTransform[] pose)
    {
        var (start, now) = (MotionMath.LocalSpace(rig.Skeleton, rig.Pose), MotionMath.LocalSpace(rig.Skeleton, pose));
        return new[] { "j_sebo_a", "j_sebo_b", "j_sebo_c" }.Max(name => Degrees(start[rig.At(name)].Rotation, now[rig.At(name)].Rotation));
    }

    /// <summary>The aim that puts the plain drag's palm centre at <paramref name="centre"/>.</summary>
    static Vector3 AimFor(Rig rig, IkDrag drag, PalmRig palm, Vector3 centre)
    {
        var aim = centre;
        for (var i = 0; i < 6; i++)
            aim += centre - palm.CentreOf(drag.MoveTo(rig.Pose, aim, 0)[palm.Hand]);
        return aim;
    }

    static float Degrees(Quaternion a, Quaternion b) =>
        2 * MathF.Acos(Math.Clamp(MathF.Abs(Quaternion.Dot(Quaternion.Normalize(a), Quaternion.Normalize(b))), 0f, 1f)) * 180 / MathF.PI;

    /// <summary>How deep each finger's points sink past the press the fit asks for (metres; negative: clear of it), thumb first as the rig lists them.</summary>
    internal static (HandFinger Finger, float Depth)[] FingerDepths(PalmRig palm, ContactSurface surface, MotionTransform[] pose, ContactFit fit, Vector3 shift) =>
    [
        .. palm.Fingers.Chains.Select(chain => (chain.Finger,
            PalmRig.Points(chain, pose).Max(point => HandContactDrag.FingerRadius - surface.Signed(point + shift, 0.05f)) - ContactFits.Press(fit))),
    ];

    /// <summary>
    /// Drags <paramref name="hand"/> so its plain palm centre is at <paramref name="near"/>, settles it in full on <paramref name="surface"/> and
    /// checks the palm's gap (within 2 mm) and facing, the wrist's range and the fingers; the result and the pose.
    /// </summary>
    static (HandContactResult Result, MotionTransform[] Pose) Settle(Rig rig, string hand, BodySurface surface, Vector3 near, string where,
        ContactFit fit = ContactFit.Natural, DragHolds? holds = null, Func<int, bool>? locked = null, bool fingers = true, Matrix4x4? world = null,
        LinkIk.Posing.DrawnPose? drawn = null)
    {
        var (contact, drag) = Contact(rig, hand, surface, holds, locked, world, drawn);
        contact.Fit = fit;
        var palm = contact.Palm;
        var aim = AimFor(rig, drag, palm, near);
        var plain = drag.MoveTo(rig.Pose, aim, 0);
        var settled = contact.Apply(rig.Pose, plain, aim, 0, full: true);
        var result = contact.Last;
        Assertions.Require(result is { Snapped: true, OutOfReach: false, Full: true }, $"{hand} on {where}: the palm settles ({Describe(result)})");
        Assertions.Check(drag.ArmCap == ArmStage.Back, "the drag's whole-arm cap is back to the back after the solve");
        var shown = contact.Surface!;
        // The palm where it is drawn: the surface's world carries a gaze, the shift a drawn offset.
        var shift = contact.Shift(settled);
        var centre = palm.CentreOf(settled[palm.Hand]) + shift;
        var gap = shown.Signed(centre, 0.1f);
        Console.WriteLine($"  {hand} on {where} ({fit}): {Describe(result)}, gap {gap * 100:F2} cm");
        Assertions.Check(MathF.Abs(gap - ContactFits.Gap(fit)) <= 0.002f, $"{hand} on {where}: the palm centre is {gap * 100:F2} cm off, {ContactFits.Gap(fit) * 100:F1} cm asked");
        Assertions.Check(MathF.Abs(result!.Gap!.Value - gap) < 1e-4f, "the result reports the gap");
        Assertions.Check(Vector3.Distance(settled[palm.Hand].Position, drag.Last!.Aim!.Value) <= HandContactDrag.ReachTolerance + 1e-4f,
            $"{hand} on {where}: the drag's report is the settled solve");
        if (result.Tilt == 0 && shown.Closest(centre, 0.1f) is { } spot)
        {
            var facing = Vector3.Dot(palm.NormalOf(settled[palm.Hand].Rotation), spot.Normal);
            Assertions.Check(facing < -MathF.Cos(15 * MathF.PI / 180), $"{hand} on {where}: the palm faces the surface (cos {facing:F3})");
        }
        Assertions.Check(result.WristExcess < 0.5f, $"{hand} on {where}: the wrist is within its range ({result.WristExcess:F2}° past)");
        if (fingers)
        {
            var depths = FingerDepths(palm, shown, settled, fit, shift);
            var inside = depths.Where(item => item.Depth > HandContactDrag.FingerTolerance + 5e-4f).ToArray();
            Assertions.Check(inside.Length == 0, $"{hand} on {where}: no finger sinks in ({string.Join(", ", depths.Select(item => $"{item.Finger} {item.Depth * 1000:F1} mm"))})");
            var touching = depths.Where(item => item.Finger != HandFinger.Thumb && MathF.Abs(item.Depth) <= HandContactDrag.FingerTolerance + 1e-4f).ToArray();
            Assertions.Check(touching.Length >= 3, $"{hand} on {where}: at least three fingers touch, within 2 mm ({string.Join(", ", depths.Select(item => $"{item.Finger} {item.Depth * 1000:F1} mm"))})");
            Assertions.Check(touching.All(item => result.Touching.Contains(item.Finger.ToString().ToLowerInvariant())), "the result names the fingers that touch");
        }
        return (result, settled);
    }

    internal static string Describe(HandContactResult? result) => result == null ? "no result" :
        $"snapped {result.Snapped}, out of reach {result.OutOfReach}, distance {result.Distance * 100:F1} cm, turn {result.Turn}°, tilt {result.Tilt}°, " +
        $"slides {result.Slides}, touching [{string.Join(", ", result.Touching)}], wrist past {result.WristExcess:F1}°, {result.Candidates} tried, {result.Milliseconds:F2} ms";

    // ---- Scenarios ----

    static void PalmFromBones()
    {
        var rig = Build();
        foreach (var (hand, sx) in new[] { ("j_te_l", 1f), ("j_te_r", -1f) })
        {
            var palm = PalmRig.For(rig.Skeleton, hand);
            Assertions.Require(palm != null, $"{hand}'s bones give a palm");
            var at = rig.Pose[rig.At(hand)];
            var normal = palm!.NormalOf(at.Rotation);
            Assertions.Check(normal.X * sx < -0.5f, $"{hand}'s palm normal points out of the palm, toward the body at rest ({normal})");
            var bases = new[] { "hito", "naka", "kusu", "ko" }.Select(finger => rig.Pose[rig.At($"j_{finger}_a{hand[^2..]}")].Position).ToArray();
            var mean = bases.Aggregate(Vector3.Zero, (sum, point) => sum + point) / bases.Length;
            var centre = at.Position + PalmRig.CentreShare * (mean - at.Position);
            Assertions.Check(Vector3.Distance(palm.CentreOf(at), centre) < 1e-5f, $"{hand}'s palm centre is the blend of the wrist and the finger bases");
            Assertions.Check(palm.Forearm == rig.At("j_ude_b" + hand[^2..]) && palm.Upper == rig.At("j_ude_a" + hand[^2..]) && palm.Helper == rig.At("n_hte" + hand[^2..]),
                $"{hand}'s palm knows its limb and wrist helper");
        }
        var (bare, _, _) = IkScenarios.Setup();
        Assertions.Check(PalmRig.For(bare, "j_te_l") == null, "a hand without fingers has no palm");
        Assertions.Check(PalmRig.For(rig.Skeleton, "j_asi_d_l") == null, "a foot has no palm");
    }

    static void SettlesOnTheChest()
    {
        var rig = Build();
        var surface = Surface((Torso, 0));
        var (left, _) = Settle(rig, "j_te_l", surface, new Vector3(0.06f, 1.25f, 0.145f), "the chest");
        Assertions.Check(left.Actor == 200, "the spot is the posed actor's");
        Settle(rig, "j_te_r", surface, new Vector3(-0.06f, 1.25f, 0.145f), "the chest");
    }

    static void SettlesOnTheThigh()
    {
        // A seated thigh, level and forward from the hip, beside the torso.
        var rig = Build();
        var surface = Surface((Torso, 0), (Capsule(new Vector3(0.1f, 0.95f, 0), new Vector3(0.1f, 0.95f, 0.43f), 0.07f), 0),
            (Capsule(new Vector3(-0.1f, 0.95f, 0), new Vector3(-0.1f, 0.95f, 0.43f), 0.07f), 0));
        Settle(rig, "j_te_l", surface, new Vector3(0.12f, 1.05f, 0.17f), "the thigh");
        Settle(rig, "j_te_r", surface, new Vector3(-0.12f, 1.05f, 0.17f), "the thigh");
    }

    static void SettlesOnAPartnersShoulder()
    {
        var rig = Build();
        var surface = Surface((Torso, 0), (Sphere(new Vector3(0.12f, 1.32f, 0.40f), 0.065f), 1));
        var (result, _) = Settle(rig, "j_te_l", surface, new Vector3(0.12f, 1.30f, 0.31f), "a partner's shoulder");
        Assertions.Check(result.Actor == 201, "the spot is the partner's");
    }

    static void FitSetsTheGap()
    {
        var rig = Build();
        var surface = Surface((Torso, 0));
        var gaps = new List<float>();
        foreach (var fit in Enum.GetValues<ContactFit>())
        {
            var (result, _) = Settle(rig, "j_te_l", surface, new Vector3(0.06f, 1.25f, 0.145f), "the chest", fit);
            gaps.Add(result.Gap!.Value);
        }
        Assertions.Check(gaps.Zip(gaps.Skip(1)).All(pair => pair.First > pair.Second), $"Loose rests farthest and Pressed nearest ({string.Join(", ", gaps.Select(gap => $"{gap * 100:F2}"))} cm)");
        Assertions.Check(gaps[^1] < 0, "Pressed presses in");
    }

    static void SlidesIntoReach()
    {
        // A wall in front, its nearest spot to where the stretched hand stops just past reach: the spot slides toward the shoulder.
        var rig = Build();
        var (result, _) = SettleAt(rig, Surface((Wall(0.45f), 0)), new Vector3(0.42f, 1.2f, 0.5f));
        Assertions.Check(result is { Snapped: true, OutOfReach: false }, $"the palm settles on the wall ({Describe(result)})");
        Assertions.Check(result!.Slides >= 1, $"it slid toward the shoulder to get there ({result.Slides})");
        Assertions.Check(MathF.Abs(result.Gap!.Value - ContactFits.Gap(ContactFit.Natural)) <= 0.002f, $"at the gap ({result.Gap * 100:F2} cm)");
    }

    static (HandContactResult? Result, MotionTransform[] Pose) SettleAt(Rig rig, BodySurface surface, Vector3 aim)
    {
        var (contact, drag) = Contact(rig, "j_te_l", surface);
        var plain = drag.MoveTo(rig.Pose, aim, 0);
        var settled = contact.Apply(rig.Pose, plain, aim, 0, full: true);
        Console.WriteLine($"  wall: {Describe(contact.Last)}");
        return (contact.Last, settled);
    }

    static void OutOfReachStaysAsDragged()
    {
        // A ball past full stretch, 4 cm beyond where the stretched palm stops: no slide brings it nearer.
        var rig = Build();
        var hand = rig.At("j_te_l");
        var palm = PalmRig.For(rig.Skeleton, "j_te_l")!;
        var probe = new IkDrag(rig.Skeleton, hand, [hand], ["j_te_l"], new DragHolds(), true, false);
        var aim = new Vector3(0.3f, 1.35f, 0.8f);
        var stretched = palm.CentreOf(probe.MoveTo(rig.Pose, aim, 0)[hand]);
        var away = Vector3.Normalize(stretched - rig.Pose[rig.At("j_ude_a_l")].Position);
        var (contact, drag) = Contact(rig, "j_te_l", Surface((Sphere(stretched + away * 0.07f, 0.03f), 0)));
        var plain = drag.MoveTo(rig.Pose, aim, 0);
        var report = drag.Last;
        var settled = contact.Apply(rig.Pose, plain, aim, 0, full: true);
        Assertions.Check(contact.Last is { Snapped: true, OutOfReach: true }, $"the ball is out of reach ({Describe(contact.Last)})");
        // What of the hand lies in the ball comes out, as near as may be: a finger by its own turn or the hand with it.
        var moved = Vector3.Distance(palm.CentreOf(settled[hand]), palm.CentreOf(plain[hand]));
        Assertions.Check(moved < .03f && MathF.Abs(moved - contact.Last!.Lifted) < .001f, $"the hand stays about where the drag left it ({moved * 1000:F0} mm off, {contact.Last!.Lifted * 1000:F0} said)");
        float Deepest(MotionTransform[] pose) => palm.Fingers.Chains.SelectMany(chain => PalmRig.Parts(chain, pose)).Max(part => -contact.Surface!.Signed(part, .1f, out _, true));
        Assertions.Check(Deepest(settled) <= HandContactDrag.TipInside && Deepest(settled) <= MathF.Max(Deepest(plain), 0) + 1e-6f,
            $"and no finger is left deep inside the ball ({Deepest(plain) * 1000:F1} mm as dragged, {Deepest(settled) * 1000:F1} after)");
        Assertions.Check(settled[hand] != rig.Pose[hand], "not back where the drag began");
        Assertions.Check(drag.Last is { } last && last.Aim == report!.Aim && last.Miss == report.Miss, "the drag's report is the plain solve's");
        Assertions.Check(ContactDrags.OutOfReach.StartsWith("Out of reach", StringComparison.Ordinal), "the status line says Out of reach");
    }

    static void NothingNearLeavesTheDrag()
    {
        var rig = Build();
        var aim = new Vector3(0.4f, 1.15f, 0.2f);
        var (contact, drag) = Contact(rig, "j_te_l", Surface((Sphere(new Vector3(2, 2, 2), 0.1f), 0)));
        var plain = drag.MoveTo(rig.Pose, aim, 0);
        Assertions.Check(ReferenceEquals(contact.Apply(rig.Pose, plain, aim, 0, true), plain) && contact.Last is { Snapped: false }, "nothing within 6 cm: the drag's own pose");
        contact.Surface = null;
        Assertions.Check(ReferenceEquals(contact.Apply(rig.Pose, plain, aim, 0, true), plain) && contact.Last == null, "no surface yet: the drag's own pose, no result");
    }

    static void LockedFingersKeepTheirPose()
    {
        var rig = Build();
        int[] held = [rig.At("j_hito_b_l"), rig.At("j_oya_a_l"), rig.At("n_hte_l")];
        var (_, pose) = Settle(rig, "j_te_l", Surface((Torso, 0)), new Vector3(0.06f, 1.25f, 0.145f), "the chest", locked: held.Contains, fingers: false);
        var (start, now) = (MotionMath.LocalSpace(rig.Skeleton, rig.Pose), MotionMath.LocalSpace(rig.Skeleton, pose));
        foreach (var bone in held)
            Assertions.Check(Degrees(start[bone].Rotation, now[bone].Rotation) < 0.01f, $"locked {rig.Skeleton.Bones[bone].Name} keeps its turn");
        var curled = new[] { "j_naka_b_l", "j_kusu_b_l", "j_ko_b_l" }.Count(name => Degrees(start[rig.At(name)].Rotation, now[rig.At(name)].Rotation) > 1);
        Assertions.Check(curled > 0, "the unlocked fingers still curl");
    }

    static void WholeArmSettles()
    {
        var rig = Build();
        var holds = new DragHolds { WholeArm = true };
        var (_, drag) = Contact(rig, "j_te_l", null, holds);
        Assertions.Check(drag.Moves == IkMove.ArmReach, "the drag is the whole arm's");
        Settle(rig, "j_te_l", Surface((Torso, 0)), new Vector3(0.06f, 1.25f, 0.145f), "the chest (whole arm)", holds: holds);
    }

    /// <summary>
    /// A whole arm drawn over a partner's ball at its elbow while its palm settles on another: contact's solves leave the drag's own on their way round,
    /// so an aim held still holds the arm still, and a drag begun anew knows nothing of the last one.
    /// </summary>
    static void ContactKeepsAWayOfItsOwn()
    {
        var rig = Build();
        var holds = new DragHolds { WholeArm = true };
        var middle = new Vector3(.3f, 1.3f, .38f);
        var elbow = new IkDrag(rig.Skeleton, rig.At("j_te_l"), [rig.At("j_te_l")], ["j_te_l"], new DragHolds(), true, false).MoveTo(rig.Pose, middle, 0)[rig.At("j_ude_b_l")].Position;
        var surface = Surface((Sphere(elbow, .05f), 1), (Sphere(middle + new Vector3(0, 0, .16f), .1f), 1));
        var ((contact, drag), (_, alone)) = (Contact(rig, "j_te_l", surface, holds), Contact(rig, "j_te_l", null, holds));
        drag.Obstacle = alone.Obstacle = new PosedSurface(contact.Surface!, rig.Skeleton, rig.Pose, drag.Touches, 200);
        var (settled, apart, moved, most) = (0, 0, 0, 0f);
        MotionTransform[] last = rig.Pose, first = rig.Pose;
        for (var i = 0; i <= 400; i++)
        {
            // There, then held still for as long.
            var aim = middle + new Vector3(1, -1, 0) * (.0004f * (Math.Min(i, 200) - 100));
            var plain = drag.MoveTo(rig.Pose, aim, 0);
            apart += plain.SequenceEqual(alone.MoveTo(rig.Pose, aim, 0)) ? 0 : 1;
            var pose = contact.Apply(rig.Pose, plain, aim, 0, full: false);
            settled += contact.Last is { Snapped: true, OutOfReach: false } ? 1 : 0;
            drag.Keep();
            alone.Keep();
            var step = new[] { "j_te_l", "j_ude_b_l" }.Max(bone => Vector3.Distance(pose[rig.At(bone)].Position, last[rig.At(bone)].Position));
            if (i > 210)
                (moved, most) = (moved + (step > .001f ? 1 : 0), MathF.Max(most, step));
            if (i == 0)
                first = plain;
            last = pose;
        }
        Console.WriteLine($"  whole arm with contact: {settled} of 401 settled, {apart} plain solves apart from a drag's without contact, held still it moves {most * 1000:F2} mm at most");
        Assertions.Check(settled > 100 && apart == 0, $"contact leaves the drag's own solves as they are without it ({settled} settled, {apart} apart)");
        Assertions.Check(moved == 0, $"an aim held still holds the arm still ({moved} of 190 sends moved it, by up to {most * 1000:F1} mm)");
        var (_, again) = Contact(rig, "j_te_l", null, holds);
        again.Obstacle = drag.Obstacle;
        Assertions.Check(again.MoveTo(rig.Pose, middle - new Vector3(1, -1, 0) * .04f, 0).SequenceEqual(first), "the next drag begins without the last one's way");
    }

    /// <summary>A palm dragged to and fro where two of its turns score the same keeps the one it was shown with.</summary>
    static void ThePalmKeepsItsTurn()
    {
        var rig = Build();
        var surface = Surface((Torso, 0));
        // The turn is counted from the dragged hand, which turns a little itself.
        static bool Other(float? a, float? b) => a is { } one && b is { } two && MathF.Abs(MathF.IEEERemainder(one - two, 360)) > 10;
        // Where a palm that remembers nothing goes over to another turn, across the chest and up it.
        var places = new List<(Vector3 At, Vector3 Way)>();
        var (alone, plain) = Contact(rig, "j_te_l", surface);
        foreach (var way in new Vector3[] { new(1, 0, 0), new(0, 1, 0), new(1, 1, 0), new(1, -1, 0) })
        {
            float? was = null;
            for (var i = -150; i <= 150; i++)
            {
                var aim = OnChest + way * i * .001f;
                alone.Apply(rig.Pose, plain.MoveTo(rig.Pose, aim, 0), aim, 0, full: false);
                var turn = alone.Last is { Snapped: true, OutOfReach: false } ? alone.Last.Turn : null;
                if (Other(turn, was))
                    places.Add((aim - way * .0005f, way));
                was = turn;
            }
        }
        Assertions.Require(places.Count > 0, "there are places where two turns score the same");
        var (changes, most) = (0, 0f);
        foreach (var (at, way) in places)
        {
            var (contact, drag) = Contact(rig, "j_te_l", surface);
            float? was = null;
            var last = rig.Pose;
            for (var i = 0; i < 40; i++)
            {
                var aim = at + way * (i % 2 == 0 ? .001f : -.001f);
                var pose = contact.Apply(rig.Pose, drag.MoveTo(rig.Pose, aim, 0), aim, 0, full: false);
                drag.Keep();
                if (i > 1)
                    (changes, most) = (changes + (Other(contact.Last!.Turn, was) ? 1 : 0), MathF.Max(most, Vector3.Distance(pose[contact.Palm.Hand].Position, last[contact.Palm.Hand].Position)));
                (was, last) = (contact.Last!.Turn, pose);
            }
        }
        Console.WriteLine($"  a palm to and fro over {places.Count} places where its best turn changes: {changes} changes in {places.Count * 38} frames, the hand {most * 1000:F1} mm a frame at most");
        Assertions.Check(changes == 0, $"the palm keeps its turn ({changes} changes)");
        Assertions.Check(most < .01f, $"and the hand doesn't jump ({most * 1000:F1} mm)");
    }

    /// <summary>Let go on a body, the hand goes from the drag's own pose to the settled one over a few frames, ends on it bit for bit and moves nothing else.</summary>
    static void LetGoTheHandGoesThere()
    {
        var rig = Build();
        var (contact, drag) = Contact(rig, "j_te_l", Surface((Torso, 0)));
        var aim = AimFor(rig, drag, contact.Palm, OnChest);
        var plain = drag.MoveTo(rig.Pose, aim, 0);
        var settled = contact.Apply(rig.Pose, plain, aim, 0, full: true);
        Assertions.Require(contact.Last is { Snapped: true, OutOfReach: false }, "the palm settles");
        float Farthest(MotionTransform[] a, MotionTransform[] b) => Enumerable.Range(0, a.Length).Max(i => Vector3.Distance(a[i].Position, b[i].Position));
        var whole = Farthest(plain, settled);
        foreach (var seconds in new[] { 1 / 60f, .1f })
        {
            var (ease, shown, frames, step) = (new ReleaseEase(rig.Skeleton, plain, settled), plain, 0, 0f);
            while (ease.Behind && frames < 100)
            {
                var next = ease.Apply(seconds);
                ease.Keep();
                (step, shown, frames) = (MathF.Max(step, Farthest(shown, next)), next, frames + 1);
                if (ease.Behind)
                    Assertions.Check(Enumerable.Range(0, next.Length).All(b => plain[b] != settled[b] || next[b] == plain[b]), "a bone the settling leaves alone stays");
            }
            Console.WriteLine($"  a release over {whole * 1000:F0} mm in frames of {seconds * 1000:F0} ms: {frames} frames, {step * 1000:F0} mm in one at most");
            Assertions.Check(ReferenceEquals(shown, settled), "it ends on the settled pose");
            Assertions.Check(frames > 2 && step < whole / 2, $"it takes a few frames ({frames}, {step * 1000:F0} mm in one)");
            Assertions.Check(ease.Seconds <= ReleaseEase.Longest, "and no longer than it may");
        }
        var refused = new ReleaseEase(rig.Skeleton, plain, settled);
        refused.Apply(1 / 60f);
        Assertions.Check(Farthest(refused.Apply(1 / 60f), plain) == Farthest(new ReleaseEase(rig.Skeleton, plain, settled).Apply(1 / 60f), plain), "a pose that wasn't shown doesn't take it on");
        Assertions.Check(ReferenceEquals(refused.Apply(null), settled), "a drag that ends at once is put there");
        var still = new ReleaseEase(rig.Skeleton, settled, settled);
        still.Apply(1 / 60f);
        still.Keep();
        Assertions.Check(!still.Behind, "a hand already there takes no time");
        // A bone scaled to 0 hides itself alone, on the way too.
        var (hidden, there) = ((MotionTransform[])plain.Clone(), (MotionTransform[])settled.Clone());
        hidden[contact.Palm.Hand] = hidden[contact.Palm.Hand] with { Scale = Vector3.Zero };
        there[contact.Palm.Hand] = there[contact.Palm.Hand] with { Scale = Vector3.Zero };
        var way = new ReleaseEase(rig.Skeleton, hidden, there).Apply(1 / 60f);
        Assertions.Check(Enumerable.Range(0, way.Length).All(b => way[b].Scale == hidden[b].Scale), "every bone keeps its scale on the way");
    }

    static void OneUndoStep()
    {
        var rig = Build();
        var captures = new PoseCaptures();
        var store = new EditStore();
        var history = new PoseHistory();
        var gestures = new PoseGestures(store, history, captures);
        var before = store.Snapshot;
        var basePose = rig.Skeleton.RestModel();
        var start = PoseFixture.Frame(captures, store, rig.Partial, basePose, Key).Final;
        var (contact, drag) = Contact(rig, "j_te_l", Surface((Torso, 0)));
        var palm = contact.Palm;
        var aim = AimFor(rig, drag, palm, new Vector3(0.06f, 1.25f, 0.145f));
        Assertions.Require(gestures.Begin(Key, GestureMode.Start), "the drag's gesture begins");
        for (var i = 1; i <= 4; i++)
        {
            var step = Vector3.Lerp(start[palm.Hand].Position, aim, i / 4f);
            Assertions.Require(gestures.Update(pose => contact.Apply(pose, drag.MoveTo(pose, step, 0), step, 0, false)), $"drag frame {i} goes through");
        }
        Assertions.Check(contact.Last is { Snapped: true, Full: false }, "the last frame's quick solve settled the palm");
        Assertions.Require(gestures.Update(pose => contact.Apply(pose, drag.MoveTo(pose, aim, 0), aim, 0, true)), "the release's full solve goes into the same gesture");
        Assertions.Check(gestures.End(), "the drag leaves an undo step");
        var final = PoseFixture.Frame(captures, store, rig.Partial, basePose, Key).Final;
        var gap = contact.Surface!.Signed(palm.CentreOf(final[palm.Hand]), 0.1f);
        Assertions.Check(MathF.Abs(gap - ContactFits.Gap(ContactFit.Natural)) <= 0.003f, $"the writer's palm rests at the gap ({gap * 100:F2} cm)");
        Assertions.Check(history.UndoCount(Key.ObjectIndex) == 1, "one undo step");
        Assertions.Check(gestures.Undo(Key.ObjectIndex) && store.Snapshot.SequenceEqual(before), "an undo restores the edits exactly");
    }

    static void QuickSolveTime()
    {
        var rig = Build();
        var surface = Surface((Torso, 0));
        (double Quick, double Worst, double Full) Time(DragHolds holds)
        {
            var (contact, drag) = Contact(rig, "j_te_l", surface, holds);
            var aim = AimFor(rig, drag, contact.Palm, new Vector3(0.06f, 1.25f, 0.145f));
            var random = new Random(5);
            double Solve(bool full)
            {
                var at = aim + PoseFixture.RandomVector(random, 0.01f);
                var clock = Stopwatch.StartNew();
                contact.Apply(rig.Pose, drag.MoveTo(rig.Pose, at, 0), at, 0, full);
                return clock.Elapsed.TotalMilliseconds;
            }
            for (var i = 0; i < 20; i++)
                Solve(false);
            var quick = Enumerable.Range(0, 200).Select(_ => Solve(false)).ToArray();
            var full = Enumerable.Range(0, 20).Select(_ => Solve(true)).ToArray();
            return (quick.Average(), quick.Max(), full.Average());
        }
        var limb = Time(new DragHolds());
        var whole = Time(new DragHolds { WholeArm = true });
        Console.WriteLine($"  hand contact (Debug build, drag solve included): limb quick {limb.Quick:F3} ms mean, {limb.Worst:F3} ms worst, full {limb.Full:F2} ms; " +
                          $"whole arm quick {whole.Quick:F3} ms mean, {whole.Worst:F3} ms worst, full {whole.Full:F2} ms");
        Assertions.Check(limb.Quick < 2, $"a drag frame's quick solve takes {limb.Quick:F2} ms on average (limb, Debug build)");
        Assertions.Check(whole.Quick < 4, $"a drag frame's quick solve takes {whole.Quick:F2} ms on average (whole arm, Debug build)");
    }

    static void BoxAndModifier()
    {
        var rig = Build();
        Assertions.Check(PoseIk.Choose(rig.Skeleton, "j_te_l", true).Contacts && PoseIk.Choose(rig.Skeleton, "j_te_r", true).Contacts, "a hand with fingers shows the Hand contact box");
        Assertions.Check(!PoseIk.Choose(rig.Skeleton, "j_asi_d_l", true).Contacts && !PoseIk.Choose(rig.Skeleton, "j_te_l", false).Contacts &&
                         !PoseIk.Choose(IkScenarios.Setup().Skeleton, "j_te_l", true).Contacts, "a foot, IK off or a hand without fingers don't");
        var holds = new DragHolds();
        Assertions.Check(holds is { HandContact: false, Fit: ContactFit.Natural }, "the box starts off, the fit Natural");
        Assertions.Check(!holds.ContactFor(false) && holds.ContactFor(true), "Alt held turns contact on for the drag");
        holds.HandContact = true;
        Assertions.Check(holds.ContactFor(false) && !holds.ContactFor(true), "Alt held turns it off for the drag while the box is on");
        Assertions.Check(ContactFits.Gap(ContactFit.Loose) == 0.02f && ContactFits.Gap(ContactFit.Natural) == 0.012f && ContactFits.Gap(ContactFit.Snug) == 0.005f &&
                         ContactFits.Gap(ContactFit.Pressed) == -0.003f, "the fits' gaps: 2, 1.2, 0.5 and -0.3 cm");
        Assertions.Check(ContactFits.Parse("snug") == ContactFit.Snug && ContactFits.Parse("tight") == null, "the Bridge's fit names");
    }

    static void SettlesThroughABodyGaze()
    {
        // A body gaze leans the chest 15° forward: the own torso is drawn leaned with it, the partner 0.45 m in front as it stands, and the
        // solve's pose has no gaze. Seen through the gaze's turn, the palm lands at the gap as drawn.
        var rig = Build();
        var built = rig.Pose[rig.At("j_sebo_c")];
        var shown = built with { Rotation = Quaternion.Normalize(Quaternion.CreateFromAxisAngle(Vector3.UnitX, 15 * MathF.PI / 180) * built.Rotation) };
        var gaze = HandContactDrag.Gazed(built, shown);
        Assertions.Check(Vector3.Distance(Vector3.Transform(built.Position, gaze), built.Position) < 1e-5f, "the gaze turns about the chest");
        var surface = Surface((Moved(Torso, gaze), 0), (Sphere(new Vector3(0.12f, 1.32f, 0.45f), 0.065f), 1));
        var (own, ownPose) = Settle(rig, "j_te_l", surface, OnChest, "the chest under a body gaze", world: gaze);
        Assertions.Check(own.Actor == 200, "the spot is the posed actor's");
        var palm = PalmRig.For(rig.Skeleton, "j_te_l")!;
        var unturned = new ContactSurface(surface, Matrix4x4.Identity).Signed(palm.CentreOf(ownPose[palm.Hand]), 0.1f);
        Assertions.Check(MathF.Abs(unturned - ContactFits.Gap(ContactFit.Natural)) > 0.004f,
            $"without the gaze's turn the palm would be {unturned * 100:F2} cm off the drawn chest (the test tells them apart)");
        Matrix4x4.Invert(gaze, out var back);
        var (partner, _) = Settle(rig, "j_te_l", surface, Vector3.Transform(new Vector3(0.12f, 1.30f, 0.36f), back), "a partner in front under a body gaze", world: gaze);
        Assertions.Check(partner.Actor == 201, "the spot is the partner's");
    }

    static void DrawnOffsetIsTakenOff()
    {
        // Customize+ draws the hand and its fingers off where the bones as built put them, however far: read where the drag begins, then taken off the aim.
        var rig = Build();
        var palm = PalmRig.For(rig.Skeleton, "j_te_l")!;
        LinkIk.Posing.DrawnPose Moved(Vector3 by) => LinkIk.Posing.DrawnPose.For(rig.Skeleton, rig.Pose,
            [.. rig.Pose.Select((bone, b) => Below(rig.Skeleton, b, palm.Hand) ? bone with { Position = bone.Position + by } : bone)])!;
        foreach (var moved in new[] { new Vector3(0, 0.015f, 0.02f), new Vector3(0, 0.2f, 0) })
            Assertions.Check(Vector3.Distance(Contact(rig, "j_te_l", null, drawn: Moved(moved)).Contact.Shift(rig.Pose), moved) < 1e-5f, $"a hand drawn {moved.Length() * 100:F1} cm aside is told so");
        // Settled without an offset, then with one drawing that hand 1.5 cm into the chest (and 1 cm along it): the drawn palm still lands at
        // the gap, where the first solve's would sink in.
        var surface = Surface((Torso, 0));
        var (_, first) = Settle(rig, "j_te_l", surface, OnChest, "the chest");
        var seen = new ContactSurface(surface, Matrix4x4.Identity);
        var spot = seen.Closest(palm.CentreOf(first[palm.Hand]), 0.1f)!.Value;
        var along = Vector3.Normalize(Vector3.Cross(spot.Normal, Vector3.UnitY));
        var into = Vector3.Transform(-spot.Normal * 0.015f + along * 0.01f, Quaternion.Inverse(Quaternion.Normalize(first[palm.Hand].Rotation)));
        Settle(rig, "j_te_l", surface, OnChest, "the chest with the hand drawn 1.5 cm in", drawn: Moved(Vector3.Transform(into, rig.Pose[palm.Hand].Rotation)));
        var unmoved = seen.Signed(palm.CentreOf(first[palm.Hand]) + Vector3.Transform(into, first[palm.Hand].Rotation), 0.1f);
        Assertions.Check(unmoved < ContactFits.Gap(ContactFit.Natural) - 0.01f, $"without taking the offset off, the first solve's drawn palm would be {unmoved * 100:F2} cm off (the test tells them apart)");
    }

    static bool Below(SkeletonDescription skeleton, int bone, int root)
    {
        for (var b = bone; b >= 0; b = skeleton.Bones[b].Parent)
            if (b == root)
                return true;
        return false;
    }

    static void WholeArmLeansOnlyForAPartner()
    {
        // A wall past the limb's reach: a partner's, the whole arm leans the back to settle on it; the actor's own (its surface wouldn't lean
        // with it), the clavicle helps but the back stays.
        var rig = Build();
        var holds = new DragHolds { WholeArm = true };
        var aim = new Vector3(0.40f, 1.22f, 0.47f);
        foreach (var (actor, own) in new[] { (1, false), (0, true) })
        {
            var (contact, drag) = Contact(rig, "j_te_l", Surface((Wall(0.50f), actor)), holds);
            var plain = drag.MoveTo(rig.Pose, aim, 0);
            var settled = contact.Apply(rig.Pose, plain, aim, 0, true);
            var result = contact.Last;
            Console.WriteLine($"  whole arm on a {(own ? "own" : "partner's")} wall: {Describe(result)}, plain lean {Lean(rig, plain):F2}°, settled lean {Lean(rig, settled):F2}°");
            Assertions.Require(result is { Snapped: true }, $"the palm finds the {(own ? "own" : "partner's")} wall");
            Assertions.Check(drag.ArmCap == ArmStage.Back, "the cap is back to the back after the solve");
            if (own)
                Assertions.Check(!result!.OutOfReach && Lean(rig, settled) < 0.01f, $"on its own body the back stays ({Lean(rig, settled):F2}°)");
            else
                Assertions.Check(!result!.OutOfReach && Lean(rig, settled) > 0.5f, $"for a partner the back leans to reach ({Lean(rig, settled):F2}°)");
        }
    }

    static void MirrorTwinGetsThePlainDrag()
    {
        // The left arm and fingers mirror onto the right: the twins take the plain drag's change, never the contact's hand turn or curl.
        var rig = Build();
        var (contact, drag) = Contact(rig, "j_te_l", Surface((Torso, 0)));
        var aim = AimFor(rig, drag, contact.Palm, OnChest);
        var plain = drag.MoveTo(rig.Pose, aim, 0);
        var settled = contact.Apply(rig.Pose, plain, aim, 0, true);
        Assertions.Require(contact.Last is { Snapped: true, OutOfReach: false }, "the palm settles on the chest");
        var names = rig.Skeleton.Bones.Select(bone => bone.Name).ToArray();
        MirrorMode Mode(int bone) => names[bone].EndsWith("_l", StringComparison.Ordinal) ? MirrorMode.Mirror : MirrorMode.None;
        var twinned = PoseMirror.Twinned(rig.Partial, rig.Pose, plain, Mode);
        var both = ContactDrags.Overlay(rig.Skeleton, plain, settled, twinned);
        var left = Enumerable.Range(0, names.Length).Where(b => names[b].EndsWith("_l", StringComparison.Ordinal)).ToArray();
        var right = Enumerable.Range(0, names.Length).Where(b => names[b].EndsWith("_r", StringComparison.Ordinal)).ToArray();
        // 0.1°: Degrees reads float noise in a unit quaternion's dot as up to 0.04°.
        var off = left.Where(b => !(Vector3.Distance(both[b].Position, settled[b].Position) < 1e-4f && Degrees(both[b].Rotation, settled[b].Rotation) < 0.1f)).ToArray();
        Assertions.Check(off.Length == 0, "the dragged side is the contact's (" + string.Join(", ", off.Select(b =>
            $"{names[b]} {Vector3.Distance(both[b].Position, settled[b].Position) * 1000:F2} mm {Degrees(both[b].Rotation, settled[b].Rotation):F2}° plain {plain[b] == settled[b]} twinned {twinned[b] == plain[b]}")) + ")");
        Assertions.Check(right.All(b => both[b] == twinned[b]), "the twin side is the plain drag's mirror, exactly");
        Assertions.Check(right.Any(b => twinned[b] != rig.Pose[b]), "the twin did move");
        var (start, now) = (MotionMath.LocalSpace(rig.Skeleton, rig.Pose), MotionMath.LocalSpace(rig.Skeleton, both));
        var naive = MotionMath.LocalSpace(rig.Skeleton, PoseMirror.Twinned(rig.Partial, rig.Pose, settled, Mode));
        var finger = rig.At("j_naka_b_r");
        Assertions.Check(Degrees(start[finger].Rotation, now[finger].Rotation) < 0.01f, "the twin's fingers don't curl");
        Assertions.Check(Degrees(start[finger].Rotation, naive[finger].Rotation) > 1, "as they would with the settled pose mirrored (the test tells them apart)");
    }

    /// <summary>
    /// A hand let go with a mirror mode, as the editor shows it: the twin with its own solve goes to its new place over the same frames, the twin given
    /// the drag's change bone by bone stays where the drag had it. Neither jumps, and both end where a release that isn't eased puts them.
    /// </summary>
    static void LetGoTheTwinGoesAlong()
    {
        var rig = Build();
        var (hand, twin) = (rig.At("j_te_l"), rig.At("j_te_r"));
        var names = rig.Skeleton.Bones.Select(bone => bone.Name).ToArray();
        var right = Enumerable.Range(0, names.Length).Where(b => names[b].EndsWith("_r", StringComparison.Ordinal)).ToArray();
        float Farthest(MotionTransform[] a, MotionTransform[] b) => Enumerable.Range(0, a.Length).Max(i => Vector3.Distance(a[i].Position, b[i].Position));
        foreach (var how in new[] { MirrorMode.Mirror, MirrorMode.Copy })
            foreach (var apart in new[] { true, false })
            {
                var what = $"{how}, {(apart ? "the twin's own solve" : "bone by bone")}";
                MirrorMode Mode(int bone) => names[bone].EndsWith("_l", StringComparison.Ordinal) ? how : MirrorMode.None;
                var (contact, drag) = Contact(rig, "j_te_l", Surface((Torso, 0)));
                var other = new IkDrag(rig.Skeleton, twin, [twin], ["j_te_r"], new DragHolds(), true, false);
                Assertions.Require(PoseMirror.TwinSolvesApart(hand, drag.Touches, twin, other.Touches), "the two arms solve apart");
                var aim = AimFor(rig, drag, contact.Palm, OnChest);
                var plain = drag.MoveTo(rig.Pose, aim, 0);
                var settled = contact.Apply(rig.Pose, plain, aim, 0, full: true);
                Assertions.Require(contact.Last is { Snapped: true, OutOfReach: false }, $"{what}: the palm settles");
                MotionTransform[] WithTwin(MotionTransform[] target, Vector3 wrist) =>
                    !apart ? target : other.MoveTo(target, PoseMirror.TwinAim(rig.Skeleton, rig.Pose, hand, twin, wrist - rig.Pose[hand].Position, how), 0);
                // As PoseEditor.Shown: what was eased, then the twins of the bone-by-bone rule on top.
                MotionTransform[] Shown(MotionTransform[] target) =>
                    apart ? target : ContactDrags.Overlay(rig.Skeleton, plain, target, PoseMirror.Twinned(rig.Partial, rig.Pose, plain, Mode));
                var (from, to) = (WithTwin(plain, aim), WithTwin(settled, contact.Last!.Aim ?? aim));
                var (ease, shown, frames, step, twinStep) = (new ReleaseEase(rig.Skeleton, from, to), Shown(from), 0, 0f, 0f);
                var (first, whole) = (shown, Farthest(Shown(from), Shown(to)));
                while (ease.Behind && frames < 100)
                {
                    var next = Shown(ease.Apply(1 / 60f));
                    ease.Keep();
                    (step, twinStep) = (MathF.Max(step, Farthest(shown, next)), MathF.Max(twinStep, right.Max(b => Vector3.Distance(shown[b].Position, next[b].Position))));
                    (shown, frames) = (next, frames + 1);
                }
                var twinWay = right.Max(b => Vector3.Distance(first[b].Position, shown[b].Position));
                Console.WriteLine($"  let go, {what}: {whole * 1000:F0} mm in {frames} frames, {step * 1000:F0} mm in one at most; the twin {twinWay * 1000:F0} mm, {twinStep * 1000:F0} in one");
                Assertions.Check(shown.SequenceEqual(Shown(to)), $"{what}: it ends where a release that isn't eased puts it");
                Assertions.Check(frames > 2 && step < whole / 2, $"{what}: no jump ({step * 1000:F0} of {whole * 1000:F0} mm in one frame)");
                Assertions.Check(right.Any(b => first[b] != rig.Pose[b]), $"{what}: the twin follows the drag");
                Assertions.Check(apart ? twinWay > .001f && twinStep < twinWay / 2 : twinStep < 1e-5f,
                    $"{what}: the twin {(apart ? "goes along" : "stays")} ({twinStep * 1000:F1} of {twinWay * 1000:F1} mm in one frame)");
            }
    }

    static void LockedTwinKeepsItsMirrorWhenTheBackLeans()
    {
        // Whole arm onto a partner's wall past the limb's reach, the right forearm locked, so the right arm takes the left's change bone by
        // bone. The settled solve leans the back differently from the plain drag, which moves the right arm with the chest; the arm's own
        // turns stay the mirror's.
        var rig = Build();
        var (forearm, upper, hand) = (rig.At("j_ude_b_r"), rig.At("j_ude_a_r"), rig.At("j_te_r"));
        var names = rig.Skeleton.Bones.Select(bone => bone.Name).ToArray();
        MirrorMode Mode(int bone) => names[bone].EndsWith("_l", StringComparison.Ordinal) ? MirrorMode.Mirror : MirrorMode.None;
        var aim = new Vector3(0.40f, 1.22f, 0.47f);
        foreach (var full in new[] { false, true })
        {
            var when = full ? "on release" : "while dragging";
            var (contact, drag) = Contact(rig, "j_te_l", Surface((Wall(0.50f), 1)), new DragHolds { WholeArm = true }, bone => bone == forearm);
            var plain = drag.MoveTo(rig.Pose, aim, 0);
            var settled = contact.Apply(rig.Pose, plain, aim, 0, full);
            Assertions.Require(contact.Last is { Snapped: true, OutOfReach: false }, $"{when}: the palm settles on the wall ({Describe(contact.Last)})");
            Assertions.Require(MathF.Abs(Lean(rig, settled) - Lean(rig, plain)) > 0.05f,
                $"{when}: the settled back leans differently ({Lean(rig, settled):F2}° against {Lean(rig, plain):F2}°)");
            var twinned = PoseMirror.Twinned(rig.Partial, rig.Pose, plain, Mode, bone => bone == forearm);
            var both = ContactDrags.Overlay(rig.Skeleton, plain, settled, twinned);
            var (start, mirrored, now) = (MotionMath.LocalSpace(rig.Skeleton, rig.Pose), MotionMath.LocalSpace(rig.Skeleton, twinned), MotionMath.LocalSpace(rig.Skeleton, both));
            Assertions.Require(Degrees(start[upper].Rotation, mirrored[upper].Rotation) > 30, $"{when}: the plain drag's mirror turns the right upper arm");
            Assertions.Check(Degrees(mirrored[upper].Rotation, now[upper].Rotation) < 0.1f,
                $"{when}: the right upper arm keeps its mirrored turn ({Degrees(start[upper].Rotation, now[upper].Rotation):F1}° of {Degrees(start[upper].Rotation, mirrored[upper].Rotation):F1}°)");
            Assertions.Check(Degrees(start[forearm].Rotation, now[forearm].Rotation) < 0.1f, $"{when}: the locked forearm keeps its turn");
            var moved = Vector3.Distance(both[hand].Position, twinned[hand].Position);
            Assertions.Check(moved < 0.05f, $"{when}: the right hand only follows the back ({moved * 100:F1} cm)");
            var palm = contact.Palm.Hand;
            Assertions.Check(Vector3.Distance(both[palm].Position, settled[palm].Position) < 1e-4f && Degrees(both[palm].Rotation, settled[palm].Rotation) < 0.1f,
                $"{when}: the dragged hand is the contact's");
        }
    }

    static void DeepInsideReadsInside()
    {
        // A fingertip 4 cm inside the chest, past the 3 cm the query reaches, reads inside: the ray from it leaves through the surface.
        var surface = new ContactSurface(Surface((Torso, 0)), Matrix4x4.Identity);
        var inside = new Vector3(0, 1.2f, 0.13f - 0.04f);
        Assertions.Check(surface.Signed(inside, 0.03f) < 0, $"4 cm inside reads inside ({surface.Signed(inside, 0.03f):F3})");
        Assertions.Check(surface.Depth(0, inside, HandContactDrag.FingerRadius, ReadOnlySpan<MotionTransform>.Empty) > HandContactDrag.FingerRadius,
            "a finger ball there sinks in");
        Assertions.Check(surface.Signed(new Vector3(0, 1.2f, 0), 0.03f) < 0, "the torso's middle reads inside");
        Assertions.Check(surface.Signed(new Vector3(0, 1.2f, 0.17f), 0.03f) == 0.03f, "4 cm outside reads outside");
        Assertions.Check(surface.Signed(new Vector3(0, 1.2f, 0.15f), 0.03f) is var near && MathF.Abs(near - 0.02f) < 0.001f, "2 cm outside reads 2 cm");
    }
}
