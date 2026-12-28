using System.Numerics;
using InstantPose.Posing;
using InstantPose.Posing.Contact;

namespace InstantPose.Game;

internal enum LightPlacementMode { Key, Highlight, Rim }
internal enum LightPlacementInput { Hover, Press, Move, Release }

/// <summary>Direction is from the hit towards the proposed light. Distance is held from the press until release.</summary>
internal readonly record struct LightPlacementHit(Vector3 Point, Vector3 Normal, Vector3 Direction, float Distance, string Bone);

/// <summary>
/// One light, moved along the actor. A press takes the original values and the distance, never a hover. All turns start from the original
/// roll. The game normalizes a turn on write, so remember what it read back for the next ownership check and for cancel.
/// </summary>
internal sealed class LightPlacement(LightList lights, LightView light, Func<string?> blocked, Action commit)
{
    private LightValues start, last;
    private LightFields written;

    public float? Distance { get; private set; }

    /// <summary>Check every partial in the snapshot, including the face. Ignore tiny jitter and hair the ray passes through.</summary>
    public static bool SamePose(LiveSlot initial, LiveSlot current, bool ignoreHair)
    {
        if (initial.Model is not { } model || model != current.Model || initial.Partial(0) == null ||
            Moved(initial.Position, current.Position) || Moved(initial.Scale, current.Scale) || Turned(initial.Rotation, current.Rotation))
            return false;
        for (var p = 0; p < model.Partials.Count; p++)
        {
            if (ignoreHair && HairChains.HairPartial(model.Partial(p)))
                continue;
            var before = initial.Partial(p);
            var now = current.Partial(p);
            if (before?.Length != now?.Length)
                return false;
            if (before == null || now == null)
                continue;
            for (var i = 0; i < before.Length; i++)
                if (Moved(before[i].Position, now[i].Position) || Turned(before[i].Rotation, now[i].Rotation) || Moved(before[i].Scale, now[i].Scale))
                    return false;
        }
        return true;

        static bool Moved(Vector3 a, Vector3 b) => !(Vector3.DistanceSquared(a, b) <= .003f * .003f);
        static bool Turned(Quaternion a, Quaternion b) => !(MathF.Abs(Quaternion.Dot(a, b)) >= .99996f);
    }

    public static string? Refusal(LightView view, LightRead read) =>
        view.Unsaved ? "This light belongs to a studio set or stage." :
        view.Hidden || !read.Visible ? "Show the light first." :
        (LightShapeId)read.Values.LightShape is not (LightShapeId.PointLight or LightShapeId.SpotLight or LightShapeId.FlatLight)
            ? "Pick a point, spot or flat light." : null;

    /// <summary>Use the triangle's interpolated normal. A palm-sized average would erase the features of a face.</summary>
    public static string? Pick(BodySurface surface, Vector3 origin, Vector3 ray, LightPlacementMode mode, LightValues light, float? distance,
        out LightPlacementHit? hit, bool ignoreHair = false)
    {
        hit = null;
        if (!float.IsFinite(origin.LengthSquared()) || !Unit(ray, out var direction) ||
            surface.Raycast(origin, direction, BodyPlace.RayReach, noHair: ignoreHair) is not { } at)
            return "Point at the selected actor.";
        return Aim(at, -direction, mode, distance ?? Vector3.Distance(light.Position, at.Point), light.Range, out hit);
    }

    internal static string? Aim(SurfacePoint at, Vector3 towardsCamera, LightPlacementMode mode, float distance, float range,
        out LightPlacementHit? hit)
    {
        hit = null;
        if (!float.IsFinite(at.Point.LengthSquared()) || !Unit(at.Normal, out var normal) || !Unit(towardsCamera, out var view))
            return "Couldn't read the surface here.";
        if (Vector3.Dot(normal, view) < 0)
            normal = -normal;
        if (!float.IsFinite(distance) || distance < LightOrbit.MinDistance)
            return "Move the light farther from the actor first.";
        if (!float.IsFinite(range) || distance >= range)
            return "Increase the light's range or move it closer.";

        var aim = mode switch
        {
            LightPlacementMode.Key => normal,
            LightPlacementMode.Highlight => Vector3.Reflect(-view, normal),
            LightPlacementMode.Rim => normal - view,
            _ => Vector3.Zero,
        };
        // Head-on, the rim has no stable side. It must come from behind the hit and still illuminate the facing surface.
        if (!Unit(aim, out var direction) || mode == LightPlacementMode.Rim &&
            (Vector3.Dot(direction, view) >= 0 || Vector3.Dot(direction, normal) <= 0))
            return "Move towards the outline.";
        hit = new LightPlacementHit(at.Point, normal, direction, distance, at.Bone);
        return null;
    }

    private static bool Unit(Vector3 value, out Vector3 unit)
    {
        var length = value.LengthSquared();
        unit = length > 1e-8f && float.IsFinite(length) ? value / MathF.Sqrt(length) : Vector3.Zero;
        return unit != Vector3.Zero;
    }

    /// <summary>Every write, cancellation included, checks identity, ownership and the fields this gesture changed.</summary>
    public string? Read(out LightValues now)
    {
        now = default;
        if (blocked() is { } why)
            return why;
        if (lights.Find(light.Id) is not { } view || view.Address != light.Address || lights.Read(light.Id) is not { } read)
            return "This light is gone.";
        now = read.Values;
        if (Distance != null && (now.LightShape != start.LightShape || now.With(last, written) != now))
            return "The light changed during placement.";
        return Refusal(view, read);
    }

    /// <summary>A miss holds the preview until a valid move, or rolls it back on release.</summary>
    public string? Step(LightPlacementInput input, LightPlacementHit? hit, float wheel)
    {
        if (input == LightPlacementInput.Hover)
            return null;
        if ((input == LightPlacementInput.Press) != (Distance == null))
            return Distance == null ? "Press on the actor first." : "Already dragging the light.";
        if (hit is not { } at)
            return input == LightPlacementInput.Release ? Cancel() : null;
        if (Read(out var now) is { } why)
            return why;
        if (input == LightPlacementInput.Press)
        {
            commit();
            start = now;
            Distance = at.Distance;
        }
        var values = start with { Position = at.Point + Distance!.Value * at.Direction };
        var fields = LightFields.Position;
        if (start.LightShape != (uint)LightShapeId.PointLight)
        {
            values = LightSetupMath.PointAt(values, at.Point);
            fields |= LightFields.Rotation;
            if (wheel != 0)
            {
                values = values with { AngularFalloffDegrees = Math.Clamp(now.AngularFalloffDegrees + wheel, 0, 180) };
                fields |= LightFields.AngularFalloffDegrees;
            }
        }
        fields &= now.Differs(values);
        if (fields != LightFields.None)
        {
            if (lights.Set(light.Id, values, fields) is { } problem)
                return problem;
            written |= fields;
            last = lights.Read(light.Id)?.Values ?? now.With(values, fields);
        }
        if (input == LightPlacementInput.Release)
        {
            Distance = null;
            written = LightFields.None;
            commit();
        }
        return null;
    }

    public string? Cancel()
    {
        var problem = written == LightFields.None ? null : Read(out _) ?? lights.Set(light.Id, start, written);
        Distance = null;
        written = LightFields.None;
        return problem;
    }
}
