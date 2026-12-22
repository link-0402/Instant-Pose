using System.Numerics;
using LinkIk;

namespace InstantPose.Posing.Contact;

/// <summary>
/// Place on body's list: the places a hand is put on in poses, as the library measured them on each person of a surface (<see cref="BodyShape"/>, and
/// the tail of <see cref="BodyParts"/>), where the body has them now. Each is the spot a click straight onto it from the front picks, on the
/// clothes over it. One that wasn't measured, isn't on the surface (the placed hand's arm, out of reach) or that another limb covers isn't
/// there. Children and Lalafell have only their shoulders, upper arms and upper back. The first call on a body measures it, some tenths of a
/// second. No game access: the offline tests compile this file.
/// </summary>
internal static class BodyPlaces
{
    // How far over a measured place its clothes are looked for, and how far under it the ray goes on, world metres.
    private const float Over = BodySurface.CoverRay, Under = 0.01f;

    /// <summary>A measured place in the body's model space: which way it faces, and how far under it the ray goes on.</summary>
    private readonly record struct Place(string Name, BodyArea Area, BodySide Side, Vector3 At, Vector3 Facing, float Depth = 0);

    /// <summary>Every person's places, each person's from the shoulders down, named as the list shows them (<see cref="PlaceSpot.Region"/>).</summary>
    public static PlaceSpot[] Of(BodySurface surface, SurfacePeople people) =>
        [.. people.All.SelectMany(person => Measured(person).Select(place => Land(surface, people, person.Drawn, place))).OfType<PlaceSpot>()];

    private static PlaceSpot? Land(BodySurface surface, SurfacePeople people, ContactBody body, Place place)
    {
        var way = Vector3.TransformNormal(place.Facing, body.World);
        var (point, scale) = (Vector3.Transform(place.At, body.World), way.Length());
        way /= scale;
        if (BodyPlace.Front(surface, point + way * Over, -way, Over + Under + place.Depth * scale, body.Actor) is not { } met ||
            BodyPlace.Outer(surface, met) is not { } at || at.Actor != body.Actor ||
            people.At(surface, at) is not var (person, vertex) || !Fits(place, person.Body.Areas[vertex], person.Body.Sides[vertex]))
            return null;
        return BodyPlace.Spot(surface, at, null, people) with { Region = place.Name };
    }

    // Whether a spot in this area can be the place's: not on another part of the body that lies over it.
    private static bool Fits(Place place, BodyArea area, BodySide side) => area switch
    {
        BodyArea.UpperArm or BodyArea.Forearm or BodyArea.Hand => place.Area is BodyArea.Shoulder or BodyArea.UpperArm && side == place.Side,
        BodyArea.Thigh or BodyArea.Knee or BodyArea.Shin or BodyArea.Foot => place.Area is BodyArea.Hips or BodyArea.Butt or BodyArea.Thigh && side == place.Side,
        BodyArea.Tail => place.Area == BodyArea.Tail,
        BodyArea.Head or BodyArea.Ear or BodyArea.Groin => false,
        _ => place.Area != BodyArea.Tail,
    };

    private static IEnumerable<Place> Measured(SurfacePerson person)
    {
        var (body, model) = (person.Body, person.Drawn.Pose);
        var shape = body.Shape();
        var (ribs, hips) = (body.BoneNamed("j_sebo_b"), body.BoneNamed("j_kosi"));
        // The topmost cut, unless the torso couldn't be cut that high.
        var chest = shape.Torso.LastOrDefault(cut => ribs >= 0 && cut.Middle.Y > body.Bones[ribs].Reference.Translation.Y);
        (bool Left, string Word, BodySide Side)[] sides = [(true, "Left", BodySide.Left), (false, "Right", BodySide.Right)];

        Place On(string name, BodyArea area, BodySpot spot, BodySide side = BodySide.Middle)
        {
            var (at, facing) = spot.At(model);
            return new Place(name, area, side, at, facing);
        }
        BodyCut? Middle(BodyArea limb, BodySide side) => shape.Limbs.FirstOrDefault(known => known.Area == limb && known.Side == side) is { Cuts: var cuts } ? cuts[cuts.Length / 2] : null;

        foreach (var (left, word, side) in sides)
            if (shape.Shoulder(left) is { } shoulder)
                yield return On($"{word} shoulder", BodyArea.Shoulder, shoulder, side);
        foreach (var (left, word, side) in sides)
            if (Middle(BodyArea.UpperArm, side) is { } arm)
                yield return On($"{word} upper arm", BodyArea.UpperArm, left ? arm.Left : arm.Right, side);
        if (person.Grown)
        {
            var bust = sides.Where(_ => person.HasBreasts).Select(at => (at.Word, at.Side, Ball: shape.Breast(at.Left))).Where(at => at.Ball != null).ToArray();
            foreach (var (word, side, ball) in bust)
                yield return On($"{word} breast", BodyArea.Breast, ball!.Front, side);
            if (bust.Length == 0 && chest != null)
                yield return On("Chest", BodyArea.Chest, chest.Front);
        }
        if (chest != null)
            yield return On("Upper back", BodyArea.Back, chest.Back);
        if (!person.Grown)
            yield break;

        if (shape.Waist is { } waist)
        {
            yield return On("Stomach", BodyArea.Belly, waist.Front);
            yield return On("Left waist", BodyArea.Belly, waist.Left);
            yield return On("Right waist", BodyArea.Belly, waist.Right);
            yield return On("Lower back", BodyArea.Back, waist.Back);
        }
        if (shape.Hips is { } widest)
        {
            yield return On("Left hip", BodyArea.Hips, widest.Left, BodySide.Left);
            yield return On("Right hip", BodyArea.Hips, widest.Right, BodySide.Right);
        }
        foreach (var (left, word, side) in sides)
            if (shape.Butt(left) is { } cheek)
                yield return On($"{word} butt cheek", BodyArea.Butt, cheek.Front, side);
        if (hips >= 0 && body.Parts().Tail?.Rings.MinBy(ring => MathF.Abs(ring.Along - .5f)) is { } half)
        {
            // Square to the tail, on the side away from the body.
            var (at, radius) = half.At(model);
            var way = half.Middle.At(model).Facing;
            var from = at - model[hips].Translation;
            from -= way * Vector3.Dot(from, way);
            if (from.Length() > 1e-4f)
                yield return new Place("Tail", BodyArea.Tail, BodySide.Middle, at + Vector3.Normalize(from) * radius, Vector3.Normalize(from), radius);
        }
        foreach (var (_, word, side) in sides)
            if (Middle(BodyArea.Thigh, side) is { } thigh)
                yield return On($"{word} thigh", BodyArea.Thigh, thigh.Front, side);
    }
}
