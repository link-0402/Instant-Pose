using System.Numerics;
using LinkIk;

namespace InstantPose.Posing.Contact;

/// <summary>
/// A person in a surface: the body the library read, and that body as the surface has it. <paramref name="Adult"/> is what the actor's look says;
/// <see cref="Grown"/> also asks the body's race.
/// </summary>
internal sealed record SurfacePerson(CharacterBody Body, ContactBody Drawn, bool Adult)
{
    /// <summary>
    /// Whether this is an adult's body other than a Lalafell's (children are <c>xx04</c>). Nobody else has a breast, butt or groin named or offered.
    /// </summary>
    public bool Grown => Adult && Body.Race % 100 == 1 && Body.Race / 100 is not (11 or 12);

    /// <summary>Whether this body's chest is a pair of breasts: a grown woman's (races of an even number). A man's is a chest, whatever bones a mod gave it.</summary>
    public bool HasBreasts => Grown && Body.Race / 100 % 2 == 0;
}

/// <summary>
/// The people the library read among a surface's bodies, by object index, and which of a body's own vertices each of the surface's is: the way from
/// a spot on the surface to the library's labels. No game access: the offline tests compile this file.
/// </summary>
internal sealed class SurfacePeople
{
    private readonly Dictionary<int, (SurfacePerson Person, int First, int[] Vertices)> people = [];

    /// <summary>
    /// The people of a surface <see cref="SurfaceBuilder"/> made of <paramref name="bodies"/> (null in <paramref name="persons"/> for one the library
    /// didn't read) with this centre and radius. The builder doesn't say where its vertices come from, so they are counted as it does; a body
    /// whose count differs from its own (<paramref name="stats"/>) is left out, and its spots are named by their bones.
    /// </summary>
    public static SurfacePeople Of(IReadOnlyList<ContactBody> bodies, IReadOnlyList<SurfacePerson?> persons, Vector3 centre, float radius, SurfaceBuildStats stats)
    {
        var made = new SurfacePeople();
        var first = 0;
        for (var b = 0; b < bodies.Count; b++)
        {
            if (persons[b] is { } person && Skinned(bodies[b], centre, radius) is var vertices && vertices.Length == stats.Bodies[b].Skinned)
                made.people[bodies[b].Actor] = (person, first, vertices);
            first += stats.Bodies[b].Skinned;
        }
        return made;
    }

    public IEnumerable<SurfacePerson> All => people.Values.Select(entry => entry.Person);

    /// <summary>The person a spot is on and the vertex of its body nearest the spot; null for a body the library didn't read.</summary>
    public (SurfacePerson Person, int Vertex)? At(BodySurface surface, SurfacePoint at)
    {
        if (!people.TryGetValue(at.Actor, out var entry))
            return null;
        var nearest = Enumerable.Range(0, 3).MinBy(corner => Vector3.DistanceSquared(surface.Corner(at.Triangle, corner), at.Point));
        return (entry.Person, entry.Vertices[surface.CornerVertex(at.Triangle, nearest) - entry.First]);
    }

    // The body's vertices in the order SurfaceBuilder skins them: by their first triangle whose corners' main bones are all posed, not excluded and
    // within reach.
    private static int[] Skinned(ContactBody body, Vector3 centre, float radius)
    {
        var skin = body.Skin;
        var reach = (radius + SurfaceBuilder.BoneMargin) * (radius + SurfaceBuilder.BoneMargin);
        var passes = new bool[skin.Bones.Length];
        for (var b = 0; b < passes.Length; b++)
            passes[b] = body.Pose[b].M44 != 0 && body.Exclude?.Contains(skin.Bones[b]) != true &&
                        (!float.IsFinite(radius) || Vector3.DistanceSquared(Vector3.Transform(body.Pose[b].Translation, body.World), centre) <= reach);
        var (vertices, taken, triangles, main) = (new List<int>(), new bool[skin.Positions.Length], skin.Triangles, skin.Main);
        for (var t = 0; t < triangles.Length; t += 3)
        {
            var (a, b, c) = (main[triangles[t]], main[triangles[t + 1]], main[triangles[t + 2]]);
            if (a >= 0 && !passes[a] || b >= 0 && !passes[b] || c >= 0 && !passes[c])
                continue;
            for (var k = t; k < t + 3; k++)
                if (!taken[triangles[k]])
                {
                    taken[triangles[k]] = true;
                    vertices.Add(triangles[k]);
                }
        }
        return [.. vertices];
    }
}
