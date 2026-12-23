using System.Numerics;
using InstantPose.Camera;
using LinkIk;

namespace InstantPose.Posing.Contact;

/// <summary>
/// The body region a spot lies in, by the bone with the most weight there, as Posegraph's "Place on body part" names its pick: head, neck,
/// chest, stomach, back, hips, tail, and with their side shoulder, upper arm, forearm, hand, thigh, knee, shin and foot. A chest or stomach spot
/// met from behind is the back. On a person the library read its labels name the region, in the same words, and tell a breast, a butt cheek, the
/// groin, an ear and a skirt apart from what is round them. Pure; the offline tests compile this file.
/// </summary>
internal static class BodyRegions
{
    /// <summary>What a spot names when its bone names no region.</summary>
    public const string Unknown = "Body";

    // A bone's name without its side: its region, whether the region takes the side, and whether it is the back from behind.
    private static readonly Dictionary<string, (string Region, bool Sided, bool Spine)> Bones = new(StringComparer.Ordinal)
    {
        ["j_kao"] = ("Head", false, false), ["j_ago"] = ("Head", false, false),
        ["j_kubi"] = ("Neck", false, false),
        ["j_sebo_c"] = ("Chest", false, true), ["j_sebo_b"] = ("Chest", false, true),
        ["j_mune"] = ("Chest", false, false), ["iv_c_mune"] = ("Chest", false, false), ["iv_kyokin_phys"] = ("Chest", false, false),
        ["j_sebo_a"] = ("Stomach", false, true), ["iv_fukubu_phys"] = ("Stomach", false, true),
        ["j_kosi"] = ("Hips", false, false), ["iv_shiri"] = ("Hips", false, false), ["ya_shiri_phys"] = ("Hips", false, false),
        ["j_sako"] = ("Shoulder", true, false), ["n_hkata"] = ("Shoulder", true, false), ["n_kataarmor"] = ("Shoulder", true, false),
        ["j_ude_a"] = ("Upper arm", true, false), ["iv_nitoukin"] = ("Upper arm", true, false),
        ["j_ude_b"] = ("Forearm", true, false), ["n_hhiji"] = ("Forearm", true, false), ["n_hijisoubi"] = ("Forearm", true, false), ["n_hte"] = ("Forearm", true, false),
        ["j_te"] = ("Hand", true, false),
        ["j_asi_a"] = ("Thigh", true, false), ["iv_daitai_phys"] = ("Thigh", true, false), ["ya_daitai_phys"] = ("Thigh", true, false),
        ["j_asi_b"] = ("Knee", true, false), ["n_hizasoubi"] = ("Knee", true, false),
        ["j_asi_c"] = ("Shin", true, false),
        ["j_asi_d"] = ("Foot", true, false), ["j_asi_e"] = ("Foot", true, false),
    };

    // Families named by their start: face and hair, fingers, toes, tails.
    private static readonly (string Start, string Region, bool Sided)[] Starts =
    [
        ("j_f_", "Head", false), ("j_kami", "Head", false), ("j_mimi", "Head", false), ("j_zera", "Head", false),
        ("iv_asi_", "Foot", true),
        ("j_oya_", "Hand", true), ("j_hito_", "Hand", true), ("j_naka_", "Hand", true), ("j_kusu_", "Hand", true), ("j_ko_", "Hand", true),
        ("iv_oya_", "Hand", true), ("iv_hito_", "Hand", true), ("iv_naka_", "Hand", true), ("iv_kusu_", "Hand", true), ("iv_ko_", "Hand", true),
        ("j_sippo", "Tail", false), ("n_sippo", "Tail", false),
    ];

    /// <summary>
    /// The region of a spot whose bone with the most weight is <paramref name="bone"/> ("Left thigh", "Chest"), met from
    /// <paramref name="behind"/> (the actor's back to the viewer); null when the bone names none.
    /// </summary>
    public static string? Of(string bone, bool behind = false)
    {
        var side = bone.EndsWith("_l", StringComparison.Ordinal) ? "Left " : bone.EndsWith("_r", StringComparison.Ordinal) ? "Right " : null;
        var name = side != null ? bone[..^2] : bone;
        if (Bones.TryGetValue(name, out var known))
            return known.Spine && behind ? "Back" : Named(known.Region, known.Sided ? side : null);
        foreach (var (start, region, sided) in Starts)
            if (bone.StartsWith(start, StringComparison.Ordinal))
                return Named(region, sided ? side : null);
        return null;
    }

    /// <summary>
    /// The region of a spot whose nearest vertex is <paramref name="vertex"/> of a person's body: the library's label for it, the bone's region where
    /// that says no more (the torso, whose back is told by the way the spot faces now). A breast, the butt and the groin are named on a grown body
    /// alone (<see cref="SurfacePerson.Grown"/>), a breast on a woman's.
    /// </summary>
    public static string? Of(SurfacePerson person, int vertex, string bone, bool behind = false)
    {
        var (area, side) = (person.Body.Areas[vertex], person.Body.Sides[vertex]);
        var sided = side switch { BodySide.Left => "Left ", BodySide.Right => "Right ", _ => null };
        return area switch
        {
            BodyArea.Head or BodyArea.Hair => "Head",
            BodyArea.Ear => Named("Ear", sided),
            BodyArea.Neck => "Neck",
            BodyArea.Collar or BodyArea.Shoulder => Named("Shoulder", sided),
            BodyArea.UpperArm => Named("Upper arm", sided),
            BodyArea.Forearm => Named("Forearm", sided),
            BodyArea.Hand => Named("Hand", sided),
            BodyArea.Breast => person.HasBreasts && sided != null ? Named("Breast", sided) : "Chest",
            BodyArea.Hips => "Hips",
            BodyArea.Butt => !person.Grown ? "Hips" : sided != null ? Named("Butt cheek", sided) : "Butt",
            BodyArea.Groin => person.Grown ? "Groin" : "Hips",
            BodyArea.Thigh => Named("Thigh", sided),
            BodyArea.Knee => Named("Knee", sided),
            BodyArea.Shin => Named("Shin", sided),
            BodyArea.Foot => Named("Foot", sided),
            BodyArea.Tail => "Tail",
            BodyArea.Skirt => "Skirt",
            _ => Of(bone, behind) ?? area switch
            {
                BodyArea.Chest => behind ? "Back" : "Chest",
                BodyArea.Belly => behind ? "Back" : "Stomach",
                BodyArea.Back => "Back",
                _ => null,
            },
        };
    }

    private static string Named(string region, string? side) => side == null ? region : side + char.ToLowerInvariant(region[0]) + region[1..];
}

/// <summary>
/// A spot picked on a body for Place on body: where it is and the normal over the patch around it (world), whose it is (object index), the bone
/// with the most weight there, and its region (<see cref="BodyRegions"/>, null when nothing names one), or its name in <see cref="BodyPlaces"/>.
/// </summary>
internal readonly record struct PlaceSpot(Vector3 Point, Vector3 Normal, int Actor, string Bone, string? Region)
{
    public string RegionName => Region ?? BodyRegions.Unknown;
}

/// <summary>What the mouse does to Place on body's pick this frame.</summary>
internal enum PlaceInput : byte
{
    None,
    Cancel,
    Place,
    PlaceAndStay,
}

/// <summary>What a pick under way does this frame: goes on, ends, or reads the bodies again (after a Shift place, once the writer has it in).</summary>
internal enum PickStep : byte
{
    Keep,
    End,
    Read,
}

/// <summary>
/// What Place on body knows before it begins: GPose, the active bone (its name and whether it is locked), the IK row for it (IK on, whether a drag
/// moves it with IK, its tip, and whether its palm can settle on a body) and whether the slot is the body.
/// </summary>
internal readonly record struct PlaceFacts(bool InGPose, string? Active, bool ActiveLocked, bool Ik, bool Drags, string? Tip, bool Contacts, bool BodySlot);

/// <summary>
/// The rules and the maths of Place on body (step H3 of the contact map), free of the game: when it can begin, which spot the mouse's ray picks
/// (the first body face it meets from the front, on the outer layer, with its region), the gizmo's move that brings the drawn palm the Fit's gap
/// off it, what the mouse does to the pick, and what a place says. No game access: the offline tests compile this file.
/// </summary>
internal static class BodyPlace
{
    /// <summary>How far around the hand's shoulder the bodies are read for a pick, world metres: past the arm and the whole arm's gain.</summary>
    public const float Radius = 1.5f;

    /// <summary>How far a pick's ray looks, world metres.</summary>
    public const float RayReach = 100;

    /// <summary>How far a ray's hit on a covered layer may lie from the outer layer above it and still pick that, world metres.</summary>
    public const float OuterReach = 0.03f;

    /// <summary>How far from a Bridge's point a spot may lie, world metres.</summary>
    public const float NearReach = 0.1f;

    /// <summary>How far a right-click may move and still cancel rather than turn the camera, pixels.</summary>
    public const float ClickSlop = 6;

    /// <summary>How long a right-click may be held and still cancel, seconds: longer is a camera turn (the game puts the cursor back after one).</summary>
    public const double ShortPress = 0.25;

    /// <summary>How long after the wheel turns the pick lets the game have the mouse over a body, seconds, so the zoom goes on.</summary>
    public const double WheelPause = 0.5;

    /// <summary>How many writer frames after a Shift place the bodies are read again: the place written, then drawn.</summary>
    public const int RereadFrames = 2;

    public const string Instructions = "Click a body to place the hand there. Shift+click keeps picking. Escape or right-click cancels.";
    public const string Again = "Click another spot, or press Escape to stop.";
    public const string Reading = "Reading the bodies…";
    public const string Unread = "Couldn't read the bodies. Click Place on body to try again.";
    public const string Cancelled = "Place on body cancelled.";
    public const string NoPlaces = "No places found on this actor near the hand.";
    public const string LightsTook = "Place on body stopped: the light pick took the view.";
    public const string PlacesTook = "Place on body stopped: placing in the view took over.";
    public const string Failed = "Place on body failed, so nothing changed.";

    /// <summary>Why Place on body can't begin now (the button's tip while it is greyed), or null.</summary>
    public static string? Refusal(PlaceFacts facts)
    {
        if (!facts.InGPose)
            return "Enter GPose first.";
        if (!facts.BodySlot || facts.Active is not (PinChains.HandL or PinChains.HandR) || facts.Active is not { } hand)
            return "Select a hand to place it.";
        if (facts.ActiveLocked)
            return $"{BoneNames.Readable(hand)} is locked. Unlock it to pose it.";
        if (!facts.Ik)
            return "Turn on IK to place a hand.";
        if (!facts.Drags)
            return facts.Tip ?? "IK can't move this hand.";
        if (!facts.Contacts)
            return "This hand has no finger bones to place.";
        return null;
    }

    /// <summary>
    /// What the mouse does to the pick in the game view: a right-click cancels it (<see cref="RightClickCancels"/>); a click on a body
    /// (<paramref name="hovering"/>) places, with Shift held keeping the pick for another spot. Escape is the Posing window's.
    /// </summary>
    public static PlaceInput Input(bool rightClick, bool click, bool shift, bool hovering) =>
        rightClick ? PlaceInput.Cancel : click && hovering ? shift ? PlaceInput.PlaceAndStay : PlaceInput.Place : PlaceInput.None;

    /// <summary>
    /// Whether a right button let go after <paramref name="held"/> seconds, <paramref name="moved"/> pixels from where it went down, is a click
    /// that cancels: short (<see cref="ShortPress"/>) and still (<paramref name="slop"/>). A camera turn is neither, though the game may put the
    /// cursor back where it began.
    /// </summary>
    public static bool RightClickCancels(double held, float moved, float slop) => held >= 0 && held < ShortPress && moved <= slop;

    /// <summary>
    /// Whether the pick keeps the mouse from the game this frame. Dalamud gives a button or the wheel to the game or not by the last frame's
    /// capture, so a click's press is kept away only by capturing before it comes: over a body (<paramref name="hovering"/>) with no button down,
    /// and through a left press that began on a body (<paramref name="leftOnBody"/>). Not while another button is down (a camera turn under way
    /// reaches the game to its end), a left press that began off every body (the game's), nor for <see cref="WheelPause"/> after the wheel turned
    /// (<paramref name="sinceWheel"/> seconds): its first notch over a body is the pick's, the zoom after it the game's.
    /// </summary>
    public static bool Capture(bool hovering, bool leftDown, bool leftOnBody, bool otherDown, double sinceWheel) =>
        hovering && !otherDown && sinceWheel >= WheelPause && (!leftDown || leftOnBody);

    /// <summary>
    /// What a pick under way does this frame (the editor's check): it ends outside GPose, or when the posed actor, the slot or the active bone isn't
    /// what it began with; waiting to read the bodies again (<paramref name="readAfter"/>, a writer frame), it reads them once the writer gets there.
    /// </summary>
    public static PickStep Next(bool inGPose, bool sameActor, bool bodySlot, bool sameHand, long? readAfter, long writerFrames) =>
        !inGPose || !sameActor || !bodySlot || !sameHand ? PickStep.End : readAfter is { } after && writerFrames >= after ? PickStep.Read : PickStep.Keep;

    /// <summary>
    /// Whether the overlay ends a pick under way, and what it says then: when the overlay can't draw it (the main or Posing window closed, GPose
    /// over), quietly; when a light's pick or a field's place takes the game view, saying so.
    /// </summary>
    public static (bool End, string? Note) Overlay(bool drawable, bool lights, bool places) =>
        !drawable ? (true, null) : lights ? (true, LightsTook) : places ? (true, PlacesTook) : (false, null);

    /// <summary>
    /// The world ray under <paramref name="mouse"/> (<paramref name="origin"/> and <paramref name="size"/> the viewport's): <see cref="ModelMath.Ray"/>
    /// for a perspective camera, and for an orthographic one (<see cref="PoseGizmo.IsOrtho"/>) the line through the near and far planes there,
    /// from the one nearer the camera (the game's depth may run reversed). Null when the camera can't be undone.
    /// </summary>
    public static (Vector3 Origin, Vector3 Direction)? Ray(Matrix4x4 view, Matrix4x4 projection, Vector2 mouse, Vector2 origin, Vector2 size)
    {
        if (!PoseGizmo.IsOrtho(projection))
            return ModelMath.Ray(view, projection, mouse, origin, size);
        if (!Matrix4x4.Invert(view, out var toWorld) || !Matrix4x4.Invert(projection, out var toView))
            return null;
        var at = (mouse - origin) / size;
        var ndc = new Vector2(at.X * 2 - 1, 1 - at.Y * 2);
        Vector3 Point(float depth)
        {
            // Through the projection alone, then the camera's place: inverting both together loses precision far from the world's origin.
            var point = Vector4.Transform(new Vector4(ndc, depth, 1), toView);
            return Vector3.Transform(new Vector3(point.X, point.Y, point.Z) / point.W, toWorld);
        }
        var (near, far) = (Point(0), Point(1));
        if (Vector3.DistanceSquared(far, toWorld.Translation) < Vector3.DistanceSquared(near, toWorld.Translation))
            (near, far) = (far, near);
        var direction = far - near;
        return direction.LengthSquared() > 1e-12f && float.IsFinite(direction.X + direction.Y + direction.Z) ? (near, Vector3.Normalize(direction)) : null;
    }

    /// <summary>
    /// The spot the ray from <paramref name="origin"/> along <paramref name="direction"/> picks (world): the first face it meets from the front
    /// (one met from behind, a sleeve's inside, is passed through), taken onto the outer layer within <see cref="OuterReach"/>, with its patch
    /// normal; null when it meets no body. <paramref name="facing"/> gives an actor's facing in the world, which tells its back;
    /// <paramref name="people"/>, the people the library read there, name the region by its labels.
    /// </summary>
    public static PlaceSpot? Pick(BodySurface surface, Vector3 origin, Vector3 direction, Func<int, Vector3?>? facing = null, SurfacePeople? people = null) =>
        direction.LengthSquared() > 1e-12f && Front(surface, origin, Vector3.Normalize(direction), RayReach) is { } hit && Outer(surface, hit) is { } at
            ? Spot(surface, at, facing, people)
            : null;

    /// <summary>
    /// The first face a ray along <paramref name="direction"/> (a unit) meets from the front within <paramref name="reach"/> metres, of
    /// <paramref name="actor"/>'s body alone when given; null when there is none.
    /// </summary>
    public static SurfacePoint? Front(BodySurface surface, Vector3 origin, Vector3 direction, float reach, int? actor = null)
    {
        for (var i = 0; i < 16 && reach > 0; i++)
        {
            if (surface.Raycast(origin, direction, reach) is not { } hit)
                return null;
            if (Vector3.Dot(surface.FaceNormal(hit.Triangle), direction) < 0 && (actor == null || hit.Actor == actor))
                return hit;
            var step = hit.Distance + 1e-4f;
            (origin, reach) = (origin + direction * step, reach - step);
        }
        return null;
    }

    /// <summary>The outer layer's spot nearest <paramref name="point"/> (world) within <paramref name="max"/> metres, as <see cref="Pick"/> gives it; null when there is none.</summary>
    public static PlaceSpot? Near(BodySurface surface, Vector3 point, float max, Func<int, Vector3?>? facing = null, SurfacePeople? people = null) =>
        surface.Closest(point, max) is { } at ? Spot(surface, at, facing, people) : null;

    /// <summary>The spot itself on the outer layer, else the outer layer's nearest within <see cref="OuterReach"/>, or null.</summary>
    public static SurfacePoint? Outer(BodySurface surface, SurfacePoint at) => surface.IsOuter(at.Triangle) ? at : surface.Closest(at.Point, OuterReach);

    /// <summary>A spot of the outer layer with its patch normal and its region.</summary>
    public static PlaceSpot Spot(BodySurface surface, SurfacePoint at, Func<int, Vector3?>? facing, SurfacePeople? people)
    {
        var normal = surface.PatchNormal(at, ContactSurface.PatchRadius);
        var behind = facing?.Invoke(at.Actor) is { } forward && Vector3.Dot(normal, forward) < 0;
        var region = people?.At(surface, at) is var (person, vertex) ? BodyRegions.Of(person, vertex, at.Bone, behind) : BodyRegions.Of(at.Bone, behind);
        return new PlaceSpot(at.Point, normal, at.Actor, at.Bone, region);
    }

    /// <summary>
    /// An actor's facing in the world from its chest bone (<c>j_sebo_c</c>): the direction in the bone's own frame that points along the model's
    /// forward (+Z) at rest (<paramref name="rest"/>, its turn in the model's reference pose), turned as the bone is now (<paramref name="world"/>),
    /// as the gaze finds the back's forward. Lying or on its side, the actor's front still faces it. About the bone's local -Y on the game's
    /// skeletons (local +X runs up the spine, +Z to the character's right), read from the rest pose so a skeleton that differs needs nothing.
    /// </summary>
    public static Vector3 Facing(Quaternion world, Quaternion rest) =>
        Vector3.Normalize(Vector3.Transform(Vector3.Transform(Vector3.UnitZ, Quaternion.Inverse(Quaternion.Normalize(rest))), Quaternion.Normalize(world)));

    /// <summary>
    /// The gizmo's move (model space) that brings the palm centre of the hand as drawn (<paramref name="drawnHand"/>, model space) to
    /// <paramref name="gap"/> world metres off <paramref name="spot"/> along its normal; <paramref name="world"/> takes the posed actor's model space
    /// to the world. Null when it can't be undone (a scale of about zero).
    /// </summary>
    public static Vector3? Move(PalmRig palm, MotionTransform drawnHand, PlaceSpot spot, float gap, Matrix4x4 world) =>
        PoseGizmo.ToModel(spot.Point + spot.Normal * gap, world) is { } centre ? centre - palm.CentreOf(drawnHand) : null;

    /// <summary>The label the pick shows at a spot: its region, and on the next line whose body it is when it isn't the posed actor's (<paramref name="owner"/>).</summary>
    public static string Label(PlaceSpot spot, string? owner) => owner == null ? spot.RegionName : $"{spot.RegionName}\n{owner}";

    /// <summary>
    /// What a place said: where the hand went, or how far short of the spot it stopped, out of reach or kept out of a body there (whole
    /// centimetres, at least 1); and what the solve couldn't bring out of a body, a finger (<see cref="HandContactResult.InsideFinger"/>: a tip
    /// or a knuckle) or the palm, with how deep it still lies.
    /// </summary>
    public static string Result(HandContactResult? contact, PlaceSpot spot, string? owner)
    {
        if (contact is not { Snapped: true })
            return "Couldn't place the hand there.";
        var still = contact.InsideFinger is { } finger
            ? $"; the {(finger == "thumb" ? finger : finger + " finger")} is still {PoseHints.Centimetres(contact.InsideDepth)} inside."
            : contact.PalmInside > 0 ? $"; the palm is still {PoseHints.Centimetres(contact.PalmInside)} inside." : ".";
        if (contact.OutOfReach)
            return (contact.Miss is { } miss ? $"The hand stops {MathF.Max(1, MathF.Round(miss * 100)):0} cm short" : "The hand stops short") + still;
        var region = spot.RegionName.ToLowerInvariant();
        return (owner == null ? $"Placed on the {region}" : $"Placed on {owner}'s {region}") + still;
    }
}
