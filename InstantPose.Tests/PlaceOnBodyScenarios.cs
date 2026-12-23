using System.Diagnostics;
using System.Numerics;
using InstantPose.Camera;
using InstantPose.Posing;
using InstantPose.Posing.Contact;
using InstantPose.Tests.Support;
using static InstantPose.Tests.HandContactScenarios;

namespace InstantPose.Tests;

/// <summary>
/// H3's Place on body (<see cref="BodyPlace"/>, <see cref="HandContactDrag.Placed"/>) on H2's synthetic bodies, each mesh given its bone: the
/// region table, the pick's ray (front faces only, the region, the back), the place on the chest, a thigh and a partner's shoulder within H2's
/// tolerances, through a body gaze and with the whole arm, the out-of-reach miss, the mouse's input (the right-click's short press, the capture),
/// the pick's life (its ends, the read after a Shift place), the camera's rays (perspective, orthographic), the facing from the chest bone, one
/// undo step and the button's refusals. Escape's cancel is the Posing window's (<c>CancelPlace</c>), which needs the game.
/// </summary>
internal static class PlaceOnBodyScenarios
{
    public static void Run()
    {
        Scenarios.Run(RegionTable);
        Scenarios.Run(PickFindsTheRegion);
        Scenarios.Run(PlacesOnTheChest);
        Scenarios.Run(PlacesOnTheThigh);
        Scenarios.Run(PlacesOnAPartnersShoulder);
        Scenarios.Run(PlacesThroughABodyGaze);
        Scenarios.Run(PlacesWithTheWholeArm);
        Scenarios.Run(OutOfReachStopsShort);
        Scenarios.Run(PlacedFingerLiftedOutOfASecondPart);
        Scenarios.Run(OutOfReachFingerLiftedOut);
        Scenarios.Run(MouseInput);
        Scenarios.Run(PickLifecycle);
        Scenarios.Run(RaysThroughTheCamera);
        Scenarios.Run(FacingFromTheChest);
        Scenarios.Run(OneUndoStep);
        Scenarios.Run(LockedHandGreysTheButton);
    }

    static readonly PartialKey Key = new(200, SkeletonSlot.Body, 0);

    // The posed actor (object 200) faces +z; the partner (201) stands in front, facing it.
    static Vector3? Facing(int actor) => actor == 200 ? Vector3.UnitZ : actor == 201 ? -Vector3.UnitZ : null;

    static Mesh LeftThigh => Capsule(new Vector3(0.1f, 0.95f, 0), new Vector3(0.1f, 0.95f, 0.43f), 0.07f);

    static Mesh RightThigh => Capsule(new Vector3(-0.1f, 0.95f, 0), new Vector3(-0.1f, 0.95f, 0.43f), 0.07f);

    /// <summary>The meshes as one surface, each on its actor (0 the posed one, object 200; 1 a partner, object 201) with every vertex on its bone.</summary>
    static BodySurface Surface(params (Mesh Mesh, int Actor, string Bone)[] shells)
    {
        var bones = shells.Select(shell => shell.Bone).Distinct().ToList();
        var (positions, normals, triangles, actor, vertexBone) = (new List<Vector3>(), new List<Vector3>(), new List<int>(), new List<int>(), new List<int>());
        foreach (var (mesh, owner, bone) in shells)
        {
            var offset = positions.Count;
            positions.AddRange(mesh.Positions);
            normals.AddRange(mesh.Normals);
            vertexBone.AddRange(Enumerable.Repeat(bones.IndexOf(bone), mesh.Positions.Length));
            triangles.AddRange(mesh.Triangles.Select(corner => corner + offset));
            actor.AddRange(Enumerable.Repeat(owner, mesh.Triangles.Length / 3));
        }
        return new BodySurface([.. positions], [.. normals], [.. triangles], [.. actor], new bool[actor.Count], [.. vertexBone], [.. bones], [200, 201]);
    }

    /// <summary>The spot a ray from <paramref name="origin"/> toward <paramref name="toward"/> picks, required.</summary>
    static PlaceSpot Pick(BodySurface surface, Vector3 origin, Vector3 toward, string where)
    {
        var spot = BodyPlace.Pick(surface, origin, toward - origin, Facing);
        Assertions.Require(spot != null, $"the ray toward {where} picks a spot");
        return spot!.Value;
    }

    /// <summary>
    /// <paramref name="hand"/> placed on <paramref name="spot"/> as the editor places it: the gizmo moved by <see cref="BodyPlace.Move"/> from the
    /// hand as drawn (the pose itself, or through <paramref name="world"/>, a body gaze, the built hand), the plain reach to there, then the
    /// contact's full solve on that very spot. The contact, the plain pose and the placed one.
    /// </summary>
    internal static (HandContactDrag Contact, IkDrag Drag, MotionTransform[] Plain, MotionTransform[] Placed) Place(Rig rig, string hand, BodySurface surface, PlaceSpot spot,
        DragHolds? holds = null, Matrix4x4? world = null, ContactFit fit = ContactFit.Natural)
    {
        var at = rig.At(hand);
        var drag = new IkDrag(rig.Skeleton, at, [at], [hand], holds ?? new DragHolds(), true, false);
        var contact = ContactDrags.For(rig.Skeleton, at, drag, null);
        Assertions.Require(contact != null, $"{hand}'s drag has hand contact");
        contact!.Surface = new ContactSurface(surface, world ?? Matrix4x4.Identity);
        contact.OwnActor = 200;
        contact.Fit = fit;
        contact.Placed = spot.Point;
        var move = BodyPlace.Move(contact.Palm, rig.Pose[at], spot, ContactFits.Gap(fit), world ?? Matrix4x4.Identity);
        Assertions.Require(move != null, "the gizmo's move is found");
        var aim = rig.Pose[at].Position + move!.Value;
        var plain = drag.MoveTo(rig.Pose, aim, 0);
        return (contact, drag, plain, contact.Apply(rig.Pose, plain, aim, 0, full: true));
    }

    /// <summary>
    /// Places and checks H2's tolerances: settled in full on the spot's actor and bone, the palm centre at the Fit's gap within 2 mm on the spot
    /// (within 1 cm along the surface) facing it, the wrist in range, no finger sunk in and <paramref name="touching"/> of them touching within 2 mm.
    /// </summary>
    internal static (HandContactResult Result, MotionTransform[] Pose) Lands(Rig rig, string hand, BodySurface surface, PlaceSpot spot, string where, DragHolds? holds = null,
        Matrix4x4? world = null, int touching = 3)
    {
        var (contact, _, _, placed) = Place(rig, hand, surface, spot, holds, world);
        var result = contact.Last;
        Assertions.Require(result is { Snapped: true, OutOfReach: false, Full: true }, $"{hand} on {where}: the palm settles ({Describe(result)})");
        var shown = contact.Surface!;
        var palm = contact.Palm;
        var shift = contact.Shift(placed);
        var centre = palm.CentreOf(placed[palm.Hand]) + shift;
        var gap = shown.Signed(centre, 0.1f);
        var on = shown.Closest(centre, 0.1f);
        var target = shown.At(spot.Point);
        Console.WriteLine($"  {hand} placed on {where} ({spot.RegionName}): {Describe(result)}, gap {gap * 100:F2} cm");
        Assertions.Check(MathF.Abs(gap - ContactFits.Gap(ContactFit.Natural)) <= 0.002f, $"{hand} on {where}: the palm centre is {gap * 100:F2} cm off, 1.2 cm asked");
        Assertions.Check(on is { } near && target is { } aimed && Vector3.Distance(near.Point, aimed.Point) <= 0.01f,
            $"{hand} on {where}: the palm rests on the picked spot ({(on is { } a && target is { } b ? Vector3.Distance(a.Point, b.Point) * 100 : float.NaN):F2} cm off)");
        Assertions.Check(result!.Actor == spot.Actor && result.Bone == spot.Bone, $"{hand} on {where}: the result names the spot's actor and bone ({result.Actor}, {result.Bone})");
        Assertions.Check(result.Slides == 0, "a picked spot never slides");
        if (result.Tilt == 0 && on is { } flat)
            Assertions.Check(Vector3.Dot(palm.NormalOf(placed[palm.Hand].Rotation), flat.Normal) < -MathF.Cos(15 * MathF.PI / 180), $"{hand} on {where}: the palm faces the surface");
        Assertions.Check(result.WristExcess < 0.5f, $"{hand} on {where}: the wrist is within its range ({result.WristExcess:F2}° past)");
        var depths = FingerDepths(palm, shown, placed, ContactFit.Natural, shift);
        Assertions.Check(depths.All(item => item.Depth <= HandContactDrag.FingerTolerance + 5e-4f),
            $"{hand} on {where}: no finger sinks in ({string.Join(", ", depths.Select(item => $"{item.Finger} {item.Depth * 1000:F1} mm"))})");
        Assertions.Check(depths.Count(item => item.Finger != HandFinger.Thumb && MathF.Abs(item.Depth) <= HandContactDrag.FingerTolerance + 1e-4f) >= touching,
            $"{hand} on {where}: at least {touching} fingers touch, within 2 mm");
        return (result, placed);
    }

    // ---- Scenarios ----

    static void RegionTable()
    {
        (string Bone, bool Behind, string? Region)[] rows =
        [
            ("j_kao", false, "Head"), ("j_f_hana", false, "Head"), ("j_kami_a", false, "Head"), ("j_mimi_l", false, "Head"), ("j_kubi", true, "Neck"),
            ("j_sebo_c", false, "Chest"), ("j_sebo_b", false, "Chest"), ("j_mune_l", false, "Chest"), ("j_mune_r", true, "Chest"),
            ("j_sebo_c", true, "Back"), ("j_sebo_a", false, "Stomach"), ("j_sebo_a", true, "Back"), ("j_kosi", false, "Hips"), ("j_kosi", true, "Hips"),
            ("j_sippo_a", false, "Tail"), ("n_sippo_a", false, "Tail"),
            ("j_sako_l", false, "Left shoulder"), ("n_hkata_r", false, "Right shoulder"),
            ("j_ude_a_l", false, "Left upper arm"), ("j_ude_a_r", false, "Right upper arm"),
            ("j_ude_b_l", false, "Left forearm"), ("n_hte_r", false, "Right forearm"),
            ("j_te_l", false, "Left hand"), ("j_hito_b_r", false, "Right hand"), ("j_oya_a_l", false, "Left hand"), ("iv_ko_c_r", false, "Right hand"),
            ("j_asi_a_l", false, "Left thigh"), ("j_asi_a_r", true, "Right thigh"), ("j_asi_b_l", false, "Left knee"), ("n_hizasoubi_r", false, "Right knee"),
            ("j_asi_c_l", false, "Left shin"), ("j_asi_c_r", false, "Right shin"), ("j_asi_d_l", false, "Left foot"), ("iv_asi_oya_a_r", false, "Right foot"),
            ("n_root", false, null), ("j_buki_sebo_l", false, null), ("", false, null),
        ];
        var wrong = rows.Where(row => BodyRegions.Of(row.Bone, row.Behind) != row.Region).Select(row => $"{row.Bone}{(row.Behind ? " behind" : "")}: {BodyRegions.Of(row.Bone, row.Behind) ?? "none"}").ToArray();
        Assertions.Check(wrong.Length == 0, $"the region table names every bone, both sides ({string.Join("; ", wrong)})");
        Assertions.Check(new PlaceSpot(Vector3.Zero, Vector3.UnitZ, 200, "n_root", null).RegionName == "Body", "a bone with no region shows Body");
    }

    static void PickFindsTheRegion()
    {
        var surface = Surface((Torso, 0, "j_sebo_c"), (LeftThigh, 0, "j_asi_a_l"), (Sphere(new Vector3(0, 1.2f, 0.4f), 0.065f), 1, "n_hkata_r"));
        var front = Pick(surface, new Vector3(0.4f, 1.3f, 1.2f), new Vector3(0.06f, 1.22f, 0.115f), "the chest");
        Assertions.Check(front is { Actor: 200, Region: "Chest" } && front.Normal.Z > 0.5f, $"the chest from the front: {front.RegionName}, normal {front.Normal}");
        var back = Pick(surface, new Vector3(0, 1.25f, -1.5f), new Vector3(0, 1.25f, 0), "the back");
        Assertions.Check(back is { Actor: 200, Region: "Back" } && back.Normal.Z < -0.5f, $"the chest from behind is the back ({back.RegionName})");
        var thigh = Pick(surface, new Vector3(0.1f, 1.8f, 0.6f), new Vector3(0.1f, 1.02f, 0.2f), "the left thigh");
        Assertions.Check(thigh is { Actor: 200, Region: "Left thigh" }, $"the thigh from above ({thigh.RegionName})");
        // From inside the torso, its front wall is met from behind and passed: the partner beyond is the pick.
        var beyond = Pick(surface, new Vector3(0, 1.2f, 0), new Vector3(0, 1.2f, 1), "the partner through the torso");
        Assertions.Check(beyond is { Actor: 201, Region: "Right shoulder" } && beyond.Normal.Z < -0.5f, $"a face met from behind is passed ({beyond.Actor}, {beyond.RegionName})");
        Assertions.Check(BodyPlace.Pick(surface, new Vector3(2, 2, 2), Vector3.UnitX, Facing) == null, "a ray that meets no body picks nothing");
        Assertions.Check(BodyPlace.Pick(surface, Vector3.Zero, Vector3.Zero, Facing) == null, "nor does a ray without a direction");
        Assertions.Check(BodyPlace.Near(surface, new Vector3(0.1f, 1.08f, 0.2f), BodyPlace.NearReach, Facing) is { Region: "Left thigh" }, "a world point picks the spot nearest it");
        Assertions.Check(BodyPlace.Label(front, null) == "Chest" && BodyPlace.Label(beyond, "Lyse") == "Right shoulder\nLyse", "the label names the region, then whose");
        var clock = Stopwatch.StartNew();
        for (var i = 0; i < 100; i++)
            BodyPlace.Pick(surface, new Vector3(0.4f, 1.3f, 1.2f), new Vector3(0.06f, 1.22f, 0.115f) - new Vector3(0.4f, 1.3f, 1.2f), Facing);
        Console.WriteLine($"  pick (ray, outer layer, patch normal): {clock.Elapsed.TotalMilliseconds / 100:F3} ms");
    }

    static void PlacesOnTheChest()
    {
        var rig = Build();
        var surface = Surface((Torso, 0, "j_sebo_c"));
        var left = Pick(surface, new Vector3(0.4f, 1.3f, 1.2f), new Vector3(0.06f, 1.25f, 0.115f), "the chest");
        var clock = Stopwatch.StartNew();
        var (result, _) = Lands(rig, "j_te_l", surface, left, "the chest");
        Console.WriteLine($"  place on the chest, whole solve with fingers: {clock.Elapsed.TotalMilliseconds:F1} ms (Debug)");
        Assertions.Check(BodyPlace.Result(result, left, null) == "Placed on the chest.", $"the status says where ({BodyPlace.Result(result, left, null)})");
        var right = Pick(surface, new Vector3(-0.4f, 1.3f, 1.2f), new Vector3(-0.06f, 1.25f, 0.115f), "the chest");
        Lands(rig, "j_te_r", surface, right, "the chest");
    }

    static void PlacesOnTheThigh()
    {
        var rig = Build();
        var surface = Surface((Torso, 0, "j_sebo_a"), (LeftThigh, 0, "j_asi_a_l"), (RightThigh, 0, "j_asi_a_r"));
        var left = Pick(surface, new Vector3(0.3f, 1.8f, 0.8f), new Vector3(0.12f, 1.015f, 0.2f), "the left thigh");
        Assertions.Check(left.Region == "Left thigh", $"the pick is the left thigh ({left.RegionName})");
        Lands(rig, "j_te_l", surface, left, "the left thigh");
        var right = Pick(surface, new Vector3(-0.3f, 1.8f, 0.8f), new Vector3(-0.12f, 1.015f, 0.2f), "the right thigh");
        Assertions.Check(right.Region == "Right thigh", $"the pick is the right thigh ({right.RegionName})");
        Lands(rig, "j_te_r", surface, right, "the right thigh");
    }

    static void PlacesOnAPartnersShoulder()
    {
        var rig = Build();
        var surface = Surface((Torso, 0, "j_sebo_c"), (Sphere(new Vector3(0.12f, 1.32f, 0.40f), 0.065f), 1, "n_hkata_r"));
        var spot = Pick(surface, new Vector3(0.13f, 1.31f, 0.2f), new Vector3(0.13f, 1.31f, 0.4f), "a partner's shoulder");
        Assertions.Check(spot is { Actor: 201, Region: "Right shoulder" }, $"the pick is the partner's right shoulder ({spot.Actor}, {spot.RegionName})");
        var (result, _) = Lands(rig, "j_te_l", surface, spot, "a partner's shoulder");
        Assertions.Check(BodyPlace.Result(result, spot, "Lyse") == "Placed on Lyse's right shoulder.", $"the status names whose ({BodyPlace.Result(result, spot, "Lyse")})");
    }

    static void PlacesThroughABodyGaze()
    {
        // A body gaze leans the chest 15° forward: the torso is drawn leaned, the solve's pose has none. The picked spot (on the drawn torso) is
        // seen through the gaze's turn, so the palm lands on it as drawn.
        var rig = Build();
        var built = rig.Pose[rig.At("j_sebo_c")];
        var gaze = HandContactDrag.Gazed(built, built with { Rotation = Quaternion.Normalize(Quaternion.CreateFromAxisAngle(Vector3.UnitX, 15 * MathF.PI / 180) * built.Rotation) });
        var surface = Surface((Moved(Torso, gaze), 0, "j_sebo_c"));
        var spot = Pick(surface, new Vector3(0.4f, 1.3f, 1.2f), Vector3.Transform(new Vector3(0.06f, 1.25f, 0.115f), gaze), "the leaned chest");
        Lands(rig, "j_te_l", surface, spot, "the chest under a body gaze", world: gaze);
    }

    static void PlacesWithTheWholeArm()
    {
        // A partner just past the arm's own reach: with Whole arm the back leans to it; on the actor's own chest the back stays.
        var rig = Build();
        var surface = Surface((Torso, 0, "j_sebo_c"), (Sphere(new Vector3(0.40f, 1.22f, 0.58f), 0.07f), 1, "j_sebo_c"));
        var spot = Pick(surface, new Vector3(0.40f, 1.22f, 0.3f), new Vector3(0.40f, 1.22f, 0.58f), "a partner past the arm's reach");
        var (limb, _, _, _) = Place(rig, "j_te_l", surface, spot);
        var holds = new DragHolds { WholeArm = true };
        var (_, pose) = Lands(rig, "j_te_l", surface, spot, "a partner past the arm's reach (whole arm)", holds);
        Console.WriteLine($"  the limb alone: {Describe(limb.Last)}; whole arm lean {Lean(rig, pose):F2}°");
        Assertions.Check(limb.Last is { OutOfReach: true }, "the limb alone can't reach the spot (the test needs the whole arm)");
        Assertions.Check(Lean(rig, pose) > 0.5f, $"the back leans to reach ({Lean(rig, pose):F2}°)");
        var chest = Pick(surface, new Vector3(0.4f, 1.3f, 0.3f), new Vector3(0.06f, 1.25f, 0.115f), "the own chest");
        var (_, own) = Lands(rig, "j_te_l", surface, chest, "the own chest (whole arm)", holds);
        Assertions.Check(Lean(rig, own) < 0.01f, $"on the actor's own body the back stays ({Lean(rig, own):F2}°)");
    }

    /// <summary>How deep under <paramref name="surface"/> each fingertip of <paramref name="palm"/>'s hand lies in <paramref name="pose"/>, as the hand inside body hint reads it.</summary>
    static float[] TipDepths(PalmRig palm, ContactSurface surface, MotionTransform[] pose) =>
        [.. palm.Fingers.Chains.Select(chain => MathF.Max(0, -surface.Signed(PalmRig.Points(chain, pose)[^1], HandInside.Reach, out _, noHair: true)))];

    /// <summary>
    /// A palm placed on the chest whose middle fingertip would land 2.4 cm inside a second part of the body (a chin, say): the full solve's lift-out
    /// bends the finger out, so the hand inside body hint stays quiet, the place is one gesture's solve, and a finger it can't free is named.
    /// </summary>
    static void PlacedFingerLiftedOutOfASecondPart()
    {
        var rig = Build();
        var torso = Surface((Torso, 0, "j_sebo_c"));
        var spot = Pick(torso, new Vector3(0.4f, 1.3f, 1.2f), new Vector3(0.06f, 1.25f, 0.115f), "the chest");
        var (first, _, _, alone) = Place(rig, "j_te_l", torso, spot);
        var palm = first.Palm;
        var middle = palm.Fingers.Chains.First(chain => chain.Finger == HandFinger.Middle);
        var points = PalmRig.Points(middle, alone);
        // Over the fingertip, off the chest: it reaches into the torso a little, as a chin pressed down would. Large enough that no triangle of the
        // chest reaches from outside it to near the fingertip: a triangle is skin whole or not at all, by its middle, and these are 2 cm long.
        var centre = points[^1] + spot.Normal * 0.02f;
        var body = Surface((Torso, 0, "j_sebo_c"), (Sphere(centre, 0.045f), 0, "j_kao"));
        var shown = new ContactSurface(body, Matrix4x4.Identity);
        Assertions.Require(TipDepths(palm, shown, alone).Max() > HandContactDrag.TipInside + 0.005f,
            $"placed without the chin, a fingertip lies inside it ({TipDepths(palm, shown, alone).Max() * 100:F1} cm)");
        var (contact, _, _, placed) = Place(rig, "j_te_l", body, spot);
        var result = contact.Last;
        Assertions.Require(result is { Snapped: true, OutOfReach: false, Full: true }, $"the palm settles on the chest ({Describe(result)})");
        var depths = TipDepths(palm, shown, placed);
        Console.WriteLine($"  placed by a chin: tips {string.Join(", ", depths.Select(depth => $"{depth * 100:F1}"))} cm under, {result!.Milliseconds:F1} ms");
        Assertions.Check(depths.Max() <= HandContactDrag.TipInside && result.InsideFinger == null, $"no fingertip is left more than 1.5 cm inside ({depths.Max() * 100:F1} cm)");
        Assertions.Check(HandInside.Check(palm, placed, shown).Hint == null, "and the hand inside body hint has nothing to say");
        Assertions.Check(Vector3.Distance(palm.CentreOf(placed[palm.Hand]), palm.CentreOf(alone[palm.Hand])) < 0.005f, "the palm still lies where it was placed");
        Assertions.Check(BodyPlace.Result(result, spot, null) == "Placed on the chest.", $"the status says where ({BodyPlace.Result(result, spot, null)})");
        Assertions.Check(BodyPlace.Result(result with { InsideFinger = "index", InsideDepth = 0.031f }, spot, null) == "Placed on the chest; the index finger is still 3 cm inside." &&
                         BodyPlace.Result(result with { InsideFinger = "thumb", InsideDepth = 0.02f }, spot, "Lyse") == "Placed on Lyse's chest; the thumb is still 2 cm inside.",
            "a finger still inside is named honestly, its tip or a knuckle");
    }

    /// <summary>
    /// Out of reach the hand stays where the plain reach left it, but for a finger the full solve lifts out of a body part it sank into (the
    /// thighs, in game, with the search's budget spent): the lift-out runs whether the search reached, slid or was cut short.
    /// </summary>
    static void OutOfReachFingerLiftedOut()
    {
        var rig = Build();
        var far = Sphere(new Vector3(0.3f, 1.35f, 1.0f), 0.1f);
        var first = Surface((Torso, 0, "j_sebo_c"), (far, 1, "j_sebo_c"));
        var spot = Pick(first, new Vector3(0.3f, 1.35f, 0.5f), new Vector3(0.3f, 1.35f, 1.0f), "a partner a metre away");
        var (contact, _, plain, _) = Place(rig, "j_te_l", first, spot);
        var palm = contact.Palm;
        var ring = palm.Fingers.Chains.First(chain => chain.Finger == HandFinger.Ring);
        var points = PalmRig.Points(ring, plain);
        var thigh = Sphere(points[^1] + Vector3.Normalize(points[^1] - points[^2]) * 0.01f, 0.035f);
        var body = Surface((Torso, 0, "j_sebo_c"), (far, 1, "j_sebo_c"), (thigh, 0, "j_asi_a_l"));
        var shown = new ContactSurface(body, Matrix4x4.Identity);
        Assertions.Require(TipDepths(palm, shown, plain).Max() > HandContactDrag.TipInside + 0.005f, "the plain reach leaves a fingertip inside the thigh");
        var (again, _, plainAgain, placed) = Place(rig, "j_te_l", body, spot);
        Assertions.Require(again.Last is { OutOfReach: true, Full: true }, $"the spot is still out of reach ({Describe(again.Last)})");
        var fingers = palm.Fingers.Chains.SelectMany(chain => chain.Bones).ToHashSet();
        Assertions.Check(Enumerable.Range(0, plain.Length).Where(b => !fingers.Contains(b)).All(b => placed[b] == plainAgain[b]),
            "the arm and the hand stay as the plain reach left them, bit for bit");
        var depths = TipDepths(palm, shown, placed);
        Assertions.Check(depths.Max() <= HandContactDrag.TipInside && again.Last!.InsideFinger == null,
            $"but no fingertip is left more than 1.5 cm inside ({string.Join(", ", depths.Select(depth => $"{depth * 100:F1}"))} cm)");
    }

    static void OutOfReachStopsShort()
    {
        // A partner a metre away: the hand reaches as far as the plain reach takes it, toward the spot, and the miss is reported.
        var rig = Build();
        var surface = Surface((Torso, 0, "j_sebo_c"), (Sphere(new Vector3(0.3f, 1.35f, 1.0f), 0.1f), 1, "j_sebo_c"));
        var spot = Pick(surface, new Vector3(0.3f, 1.35f, 0.5f), new Vector3(0.3f, 1.35f, 1.0f), "a partner a metre away");
        var (contact, drag, plain, placed) = Place(rig, "j_te_l", surface, spot);
        var result = contact.Last;
        var palm = contact.Palm;
        var wanted = spot.Point + spot.Normal * ContactFits.Gap(ContactFit.Natural);
        Console.WriteLine($"  out of reach: {Describe(result)}, miss {result?.Miss * 100:F1} cm");
        Assertions.Require(result is { Snapped: true, OutOfReach: true, Miss: not null }, $"the spot is out of reach, with a miss ({Describe(result)})");
        Assertions.Check(ReferenceEquals(placed, plain), "the hand stays where the plain reach left it, bit for bit (no jump)");
        var (before, after) = (Vector3.Distance(palm.CentreOf(rig.Pose[palm.Hand]), wanted), Vector3.Distance(palm.CentreOf(plain[palm.Hand]), wanted));
        Assertions.Check(after < before - 0.2f, $"the hand went toward the spot ({before * 100:F0} cm to {after * 100:F0} cm)");
        Assertions.Check(MathF.Abs(result!.Miss!.Value - after) < 1e-3f, $"the miss is how far the palm stops from its place ({result.Miss * 100:F1} cm, {after * 100:F1} cm)");
        Assertions.Check(result.Slides == 0, "a picked spot doesn't slide");
        Assertions.Check(drag.ArmCap == ArmStage.Back, "the drag's whole-arm cap is back to the back");
        var said = BodyPlace.Result(result, spot, null);
        Assertions.Check(said == $"Out of reach: the hand stops {MathF.Round(result.Miss.Value * 100):0} cm short.", $"the status says how far short ({said})");
        Assertions.Check(BodyPlace.Result(result with { Miss = 0.001f }, spot, null) == "Out of reach: the hand stops 1 cm short.", "a miss under a centimetre reads 1 cm");
        Assertions.Check(BodyPlace.Result(null, spot, null) == "Couldn't place the hand there.", "no result says so");
    }

    static void MouseInput()
    {
        Assertions.Check(BodyPlace.Input(true, true, false, true) == PlaceInput.Cancel, "a right-click cancels, even with a click on a body");
        Assertions.Check(BodyPlace.Input(false, true, false, true) == PlaceInput.Place, "a click on a body places");
        Assertions.Check(BodyPlace.Input(false, true, true, true) == PlaceInput.PlaceAndStay, "Shift+click places and keeps picking");
        Assertions.Check(BodyPlace.Input(false, true, false, false) == PlaceInput.None, "a click off every body does nothing");
        Assertions.Check(BodyPlace.Input(false, false, true, true) == PlaceInput.None, "hovering does nothing");

        // The right button: a short, still press cancels; a camera turn (long, even when the game puts the cursor back) or a drag doesn't.
        Assertions.Check(BodyPlace.RightClickCancels(0.1, 2, 6), "a quick still right-click cancels");
        Assertions.Check(!BodyPlace.RightClickCancels(0.6, 0, 6), "a long press let go where it began (a turn, the cursor put back) doesn't");
        Assertions.Check(!BodyPlace.RightClickCancels(0.1, 20, 6), "a quick flick that moves doesn't");
        Assertions.Check(!BodyPlace.RightClickCancels(BodyPlace.ShortPress, 0, 6) && !BodyPlace.RightClickCancels(-1, 0, 6), "the limit itself, and no press time, don't");

        // The capture: over a body with nothing down; not over nothing, nor through another button, a left press begun off a body, or just after the wheel.
        var calm = 10.0;
        Assertions.Check(BodyPlace.Capture(true, false, false, false, calm), "hovering a body keeps the next click from the game");
        Assertions.Check(BodyPlace.Capture(true, true, true, false, calm), "a left press that began on a body stays the pick's to its release");
        Assertions.Check(!BodyPlace.Capture(false, false, false, false, calm), "off every body the game has the mouse");
        Assertions.Check(!BodyPlace.Capture(true, false, false, true, calm), "a right or middle button down (a camera turn) reaches the game to its end");
        Assertions.Check(!BodyPlace.Capture(true, true, false, false, calm), "a left press that began off a body (the game's drag) is let go to the game");
        Assertions.Check(!BodyPlace.Capture(true, false, false, false, 0.1) && BodyPlace.Capture(true, false, false, false, BodyPlace.WheelPause),
            "just after the wheel turns, the zoom goes on; after the pause the body takes clicks again");
    }

    static void PickLifecycle()
    {
        Assertions.Check(BodyPlace.Next(true, true, true, true, null, 5) == PickStep.Keep, "nothing changed: the pick goes on");
        Assertions.Check(BodyPlace.Next(false, true, true, true, null, 5) == PickStep.End, "GPose ended: the pick ends");
        Assertions.Check(BodyPlace.Next(true, false, true, true, null, 5) == PickStep.End, "another actor posed: the pick ends");
        Assertions.Check(BodyPlace.Next(true, true, false, true, null, 5) == PickStep.End, "a weapon's slot: the pick ends");
        Assertions.Check(BodyPlace.Next(true, true, true, false, null, 5) == PickStep.End, "another bone active: the pick ends");
        Assertions.Check(BodyPlace.Next(true, false, true, true, 7, 9) == PickStep.End, "a change ends a pick waiting to read, too");
        Assertions.Check(BodyPlace.Next(true, true, true, true, 5 + BodyPlace.RereadFrames, 5) == PickStep.Keep &&
                         BodyPlace.Next(true, true, true, true, 5 + BodyPlace.RereadFrames, 6) == PickStep.Keep,
            "after a Shift place the bodies aren't read again before the writer has the place in");
        Assertions.Check(BodyPlace.Next(true, true, true, true, 5 + BodyPlace.RereadFrames, 5 + BodyPlace.RereadFrames) == PickStep.Read,
            $"{BodyPlace.RereadFrames} writer frames on, they are");

        Assertions.Check(BodyPlace.Overlay(true, false, false) == (false, null), "the overlay draws it: the pick goes on");
        Assertions.Check(BodyPlace.Overlay(false, true, true) == (true, null), "the overlay can't draw it (a window closed, GPose over): it ends quietly");
        Assertions.Check(BodyPlace.Overlay(true, true, false) == (true, BodyPlace.LightsTook), "a light's pick takes the view: it ends, saying so");
        Assertions.Check(BodyPlace.Overlay(true, false, true) == (true, BodyPlace.PlacesTook), "a field's place takes the view: it ends, saying so");
    }

    static void RaysThroughTheCamera()
    {
        var (origin, size) = (new Vector2(100, 50), new Vector2(800, 600));
        var eye = new Vector3(3, 1.5f, 5);
        var view = Matrix4x4.CreateLookAt(eye, new Vector3(3, 1.5f, 0), Vector3.UnitY);
        var centre = origin + size / 2;
        var right = origin + new Vector2(size.X * 0.75f, size.Y / 2);

        var perspective = Matrix4x4.CreatePerspectiveFieldOfView(MathF.PI / 3, size.X / size.Y, 0.1f, 100);
        Assertions.Check(BodyPlace.Ray(view, perspective, centre, origin, size) is var (from, toward) && Vector3.Distance(from, eye) < 1e-4f &&
                         Vector3.Distance(toward, -Vector3.UnitZ) < 1e-4f, "perspective: the centre's ray leaves the eye straight ahead");

        foreach (var (name, projection) in new[]
                 {
                     ("orthographic", Matrix4x4.CreateOrthographic(4, 3, 0.1f, 100)),
                     ("orthographic, reversed depth", Matrix4x4.CreateOrthographic(4, 3, 100, 0.1f)),
                 })
        {
            Assertions.Check(PoseGizmo.IsOrtho(projection), $"{name}: is orthographic");
            var middle = BodyPlace.Ray(view, projection, centre, origin, size);
            var aside = BodyPlace.Ray(view, projection, right, origin, size);
            Assertions.Require(middle != null && aside != null, $"{name}: the rays are found");
            var (mid, side) = (middle!.Value, aside!.Value);
            Assertions.Check(Vector3.Distance(mid.Direction, -Vector3.UnitZ) < 1e-4f && Vector3.Distance(side.Direction, -Vector3.UnitZ) < 1e-4f,
                $"{name}: every ray runs along the camera's forward, parallel ({mid.Direction}, {side.Direction})");
            Assertions.Check(Vector3.Distance(mid.Origin, eye - Vector3.UnitZ * 0.1f) < 1e-3f,
                $"{name}: the centre's ray starts on the near plane in front of the eye ({mid.Origin})");
            Assertions.Check(MathF.Abs(side.Origin.X - (eye.X + 1)) < 1e-3f && MathF.Abs(side.Origin.Y - eye.Y) < 1e-3f,
                $"{name}: a quarter of the view right is a metre right of the eye, the view 4 m wide ({side.Origin})");
        }
        Assertions.Check(BodyPlace.Ray(view, new Matrix4x4 { M44 = 1 }, centre, origin, size) == null, "a projection that can't be undone gives no ray");
    }

    static void FacingFromTheChest()
    {
        // A chest bone whose rest frame is turned off the model's axes, as the game's are: facing follows its turn from there.
        var rest = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI / 2) * Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 2);
        Assertions.Check(Vector3.Distance(BodyPlace.Facing(rest, rest), Vector3.UnitZ) < 1e-5f, "standing as at rest, the actor faces the model's forward");
        var turned = Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 2);
        Assertions.Check(Vector3.Distance(BodyPlace.Facing(turned * rest, rest), Vector3.UnitX) < 1e-5f, "turned a quarter left, it faces +x");
        var lying = Quaternion.CreateFromAxisAngle(Vector3.UnitX, -MathF.PI / 2);
        Assertions.Check(Vector3.Distance(BodyPlace.Facing(lying * rest, rest), Vector3.UnitY) < 1e-5f, "lying on its back, it faces up");

        // A torso lying on its back, seen from above: the top is the chest, from below the back (an upper-arm cross product, level, said neither).
        var surface = Surface((Capsule(new Vector3(0, 0.3f, 0), new Vector3(0, 0.3f, 0.4f), 0.13f), 0, "j_sebo_c"));
        Vector3? Up(int actor) => actor == 200 ? BodyPlace.Facing(lying * rest, rest) : null;
        var top = BodyPlace.Pick(surface, new Vector3(0, 1.5f, 0.2f), -Vector3.UnitY, Up);
        var under = BodyPlace.Pick(surface, new Vector3(0, -1, 0.2f), Vector3.UnitY, Up);
        Assertions.Check(top is { Region: "Chest" } && under is { Region: "Back" }, $"lying on its back: from above {top?.RegionName}, from below {under?.RegionName}");
    }

    static void OneUndoStep()
    {
        // The editor's place: one gesture, the quick solve as the gizmo's step, the full one on its end, through the gestures and the writer.
        var rig = Build();
        var captures = new PoseCaptures();
        var store = new EditStore();
        var history = new PoseHistory();
        var gestures = new PoseGestures(store, history, captures);
        var before = store.Snapshot;
        var basePose = rig.Skeleton.RestModel();
        PoseFixture.Frame(captures, store, rig.Partial, basePose, Key);
        var surface = Surface((Torso, 0, "j_sebo_c"));
        var spot = Pick(surface, new Vector3(0.4f, 1.3f, 1.2f), new Vector3(0.06f, 1.25f, 0.115f), "the chest");
        var at = rig.At("j_te_l");
        var drag = new IkDrag(rig.Skeleton, at, [at], ["j_te_l"], new DragHolds(), true, false);
        var contact = ContactDrags.For(rig.Skeleton, at, drag, null)!;
        contact.Surface = new ContactSurface(surface, Matrix4x4.Identity);
        contact.Placed = spot.Point;
        var aim = rig.Pose[at].Position + BodyPlace.Move(contact.Palm, rig.Pose[at], spot, ContactFits.Gap(ContactFit.Natural), Matrix4x4.Identity)!.Value;
        Assertions.Require(gestures.Begin(Key, GestureMode.Start), "the place's gesture begins");
        Assertions.Require(gestures.Update(pose => contact.Apply(pose, drag.MoveTo(pose, aim, 0), aim, 0, false)), "the gizmo's step goes through");
        Assertions.Check(contact.Last is { Snapped: true, Full: false }, "the step's quick solve settled the palm on the spot");
        Assertions.Require(gestures.Update(pose => contact.Apply(pose, drag.MoveTo(pose, aim, 0), aim, 0, true)), "the full solve goes into the same gesture");
        Assertions.Check(gestures.End(), "the place leaves an undo step");
        var final = PoseFixture.Frame(captures, store, rig.Partial, basePose, Key).Final;
        var gap = contact.Surface.Signed(contact.Palm.CentreOf(final[contact.Palm.Hand]), 0.1f);
        Assertions.Check(MathF.Abs(gap - ContactFits.Gap(ContactFit.Natural)) <= 0.003f, $"the writer's palm rests at the gap ({gap * 100:F2} cm)");
        Assertions.Check(history.UndoCount(Key.ObjectIndex) == 1, "one undo step");
        Assertions.Check(gestures.Undo(Key.ObjectIndex) && store.Snapshot.SequenceEqual(before), "an undo restores the edits exactly");
    }

    static void LockedHandGreysTheButton()
    {
        var ready = new PlaceFacts(true, "j_te_l", false, true, true, "Drag the hand.", true, true);
        Assertions.Check(BodyPlace.Refusal(ready) == null && BodyPlace.Refusal(ready with { Active = "j_te_r" }) == null, "a free hand with IK can be placed, either side");
        Assertions.Check(BodyPlace.Refusal(ready with { ActiveLocked = true, Contacts = false, Drags = false }) is { } locked && locked.Contains("is locked", StringComparison.Ordinal),
            "a locked hand greys the button, saying it is locked");
        Assertions.Check(BodyPlace.Refusal(ready with { Active = "j_asi_d_l" }) == "Select a hand to place it." && BodyPlace.Refusal(ready with { Active = null }) == "Select a hand to place it.",
            "a foot, or nothing selected, asks for a hand");
        Assertions.Check(BodyPlace.Refusal(ready with { BodySlot = false }) == "Select a hand to place it.", "a weapon's slot asks for a hand");
        Assertions.Check(BodyPlace.Refusal(ready with { Ik = false }) == "Turn on IK to place a hand.", "IK off asks for IK");
        Assertions.Check(BodyPlace.Refusal(ready with { Drags = false, Tip = "Left Forearm is locked and this drag would bend it." }) == "Left Forearm is locked and this drag would bend it.",
            "a locked arm bone says which, as the IK row's tip");
        Assertions.Check(BodyPlace.Refusal(ready with { Contacts = false }) == "This hand has no finger bones to place.", "a hand without fingers says so");
        Assertions.Check(BodyPlace.Refusal(ready with { InGPose = false }) == "Enter GPose first.", "outside GPose");
        // The IK row a hand without fingers shows: the editor reads Contacts from it.
        Assertions.Check(!PoseIk.Choose(IkScenarios.Setup().Skeleton, "j_te_l", true).Contacts && PoseIk.Choose(Build().Skeleton, "j_te_l", true).Contacts,
            "a hand with finger bones can be placed, one without can't");
    }
}
