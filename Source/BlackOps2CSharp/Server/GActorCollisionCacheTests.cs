using System.Numerics;
using T6.Content;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    [HudSuite("zombies-actor-collision-cache")]
    static void ZombiesActorCollisionCacheRegression(T6HudRig rig)
    {
        // Whole original0051c8b0 plus actual query/allocator/shape/cos/AABB
        // owners, no substituted callees. Only InterlockedExchange's OS import
        // is implemented by the original-execution harness. Full raw capture:
        // build/t6-town-fresh-20261008/cache/whole-original-constructor.json.
        var map = new T6CollisionMap(new T6ClipMap());
        var visitor = new T6ProximityVisitor(map);
        var context = T6ActorCollisionCache.Create(0x11223344, map, visitor,
            new(12f, 23f, 34f), ActorThinkProximityMask);
        uint Bits(float f) => BitConverter.SingleToUInt32Bits(f);
        void Scalar(float value, uint expected, string label) => rig.CheckEqual(Bits(value), expected, label);
        void Vec(Vector3 value, uint x, uint y, uint z, string label)
        {
            rig.Check(Bits(value.X) == x && Bits(value.Y) == y && Bits(value.Z) == z, label);
        }
        Vec(context.CgToWorld.X, 0x3f800000, 0, 0, "ZM cache basis row0 matches whole original");
        Vec(context.CgToWorld.Y, 0, 0x3f800000, 0, "ZM cache basis row1 matches whole original");
        Vec(context.CgToWorld.Z, 0, 0, 0x3f800000, "ZM cache basis row2 matches whole original");
        Vec(context.CgToWorld.W, 0, 0, 0, "ZM cache basis translation matches whole original");
        Vec(context.Mins, 0xc1700000, 0xc1700000, 0, "ZM retained mins match whole original");
        Vec(context.Maxs, 0x41700000, 0x41700000, 0x428c0000, "ZM retained maxs match whole original");
        Vec(context.CgAabbMin, 0xc178412f, 0xc178412f, 0, "ZM5230d0 AABB mins match whole original");
        Vec(context.CgAabbMax, 0x4178412f, 0x4178412f, 0x428c0000, "ZM5230d0 AABB maxs match whole original");
        Vec(context.LastOrigin, 0x41400000, 0x41b80000, 0x42080000, "ZM constructor origin matches whole original");
        var shape = context.Cylinder;
        Vec(shape.CenterPoint, 0, 0, 0x420c0000, "ZM634bd0 shape center matches whole original");
        Scalar(shape.PolygonRadius, 0x4172412f, "ZM original SSE2 cos produces exact polygon radius");
        Scalar(shape.CapsuleRadius, 0x416a0000, "ZM capsule radius matches whole original");
        Scalar(shape.HalfHeight, 0x420a8000, "ZM half height matches whole original");
        Scalar(shape.GeomRadiusValue, 0x3f000000, "ZM shape radius matches whole original");
        Scalar(shape.HeadOffset, 0x41200000, "ZM authored head offset matches whole original");
        Scalar(shape.FootOffset, 0x40000000, "ZM authored foot offset matches whole original");
        rig.Check(shape.Type == 7 && shape.Mode == 0 && context.Cache.Count == 0 && context.Cache.MaxEntries == 256,
            "ZM exact no-create-info shape kind, mode and warm-start owner match original");
        rig.Check(context.QueryOutput.QueryVisitorCount == 0 && context.QueryOutput.TotalQueryCount == 0 &&
            context.QueryOutput.TotalCachedQueryCount == 0 && context.QueryOutput.ListGeomInfo.Count == 0 &&
            context.QueryOutput.CachedQueryInfo.Contents == 0 && context.QueryOutput.CachedQueryInfo.Flags == 0 &&
            context.QueryOutput.AccumQueryInfo.Contents == 0 && context.QueryOutput.AccumQueryInfo.Flags == 0 &&
            context.QueryOutput.AccumStartOrigin == Vector3.Zero,
            "ZM4999a0/683a30/619030 logical retained query state matches whole original");
        var second = T6ActorCollisionCache.Create(0x11223345, map, visitor, Vector3.Zero, ActorThinkProximityMask);
        rig.Check(second.Cylinder.GeomId == unchecked(shape.GeomId + 1) &&
            !ReferenceEquals(second.QueryOutput, context.QueryOutput) && !ReferenceEquals(second.Cache, context.Cache),
            "native global shape identity advances while each cache retains independent subobject owners");
        bool rejected = false;
        try { _ = T6ActorCollisionCache.Create(0, map, visitor, Vector3.Zero, ActorThinkProximityMask); }
        catch (ArgumentOutOfRangeException) { rejected = true; }
        rig.Check(rejected, "actor factory rejects unsupported zero physics identity before allocating a cache");
    }
}
