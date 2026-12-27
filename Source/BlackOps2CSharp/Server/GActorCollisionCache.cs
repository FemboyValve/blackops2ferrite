using System.Numerics;

namespace T6.Game;

// Actual ZM0046e4e0's authenticated continuation0051c8b0, supported domain:
// Actor_CallThink's input has a nonzero physics identity, server=true and no
// create_info/transform/custom geom. Other create_info owners are not admitted
// through this factory. Evidence: build/t6-town-fresh-20261008/cache.
internal static class T6ActorCollisionCache
{
    internal static T6GjkContext Create(uint physicsId, T6CollisionMap map,
        T6ProximityVisitor visitor, Vector3 origin, int proximityMask)
    {
        if (physicsId == 0)
            throw new ArgumentOutOfRangeException(nameof(physicsId));
        ArgumentNullException.ThrowIfNull(map);
        ArgumentNullException.ThrowIfNull(visitor);
        return T6GjkContext.CreateZombiesActor(map, origin, visitor, proximityMask);
    }
}
