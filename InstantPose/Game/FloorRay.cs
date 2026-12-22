using System.Numerics;
using FFXIVClientStructs.FFXIV.Common.Component.BGCollision;
using InstantPose.Posing;

namespace InstantPose.Game;

/// <summary>
/// The game's own collision straight down, for Feet to ground and Sit on surface: <c>BGCollisionModule.RaycastMaterialFilter</c> as Slappy's
/// <c>LeadWalk.cs</c> (<c>FloorUnder</c>, GPL-3.0; see THIRD-PARTY-NOTICES.md) calls it. The world's collision only: characters have none, and
/// neither do studio sets, stages and props. Framework thread only.
/// </summary>
internal sealed class FloorRay : IFloor
{
    public FloorHit? Under(Vector3 from, float length)
    {
        if (!BGCollisionModule.RaycastMaterialFilter(from, -Vector3.UnitY, out var hit, length))
            return null;
        // The game leaves the hit's own Normal at zero (seen 2026-12-22); its triangle has it. The ray meets only faces turned toward it, so it
        // points up however the triangle winds.
        var normal = Vector3.Cross(hit.V2 - hit.V1, hit.V3 - hit.V1);
        return new FloorHit(hit.Point, normal.Y < 0 ? -normal : normal);
    }
}
