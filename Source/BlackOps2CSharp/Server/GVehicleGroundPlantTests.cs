using System.Numerics;

namespace T6.Game;

internal static class GVehicleGroundPlantTests
{
    [HudSuite("vehicle-groundplant")]
    static void Run(T6HudRig rig)
    {
        // Exact point fixtures obtained by executing ZM 00453950 with real brush/partition callees in Unicorn.
        // Receipt and reproducer: build/t6-transit-progress/vehicle/point-fixtures.json + point_oracle.py.
        T6ClipMap.Brush Box(float lo, float hi, int flags) => new(new(-10, -10, lo), 0x211, new(10, 10, hi), 0, 0,
            new int[6], Enumerable.Repeat(flags, 6).ToArray(), 0, 0, 0);
        var clip = new T6ClipMap
        {
            Brushes = [Box(0, 2, 3 << 20), Box(5, 6, 4 << 20)],
            Verts = [new(-10, -10, 9), new(0, 10, 9), new(10, -10, 9)], TriIndices = [0, 1, 2],
            Partitions = [new(1, 0, 0, 0)], AabbTrees = [new(new(0, 0, 9), 0, 0, new(10, 10, 1), 0)],
            Materials = [new(7 << 20, 0x211)]
        };
        void Fixture(string name, int old, T6ColPrim[] prims, Vector3 start, Vector3 end, uint fractionBits, int flags, int expectedHint, int entity)
        {
            int hint = old;
            T6VehiclePointTrace.Result trace = T6VehiclePointTrace.Trace(clip, prims, start, end, ref hint);
            rig.CheckEqual(BitConverter.SingleToUInt32Bits(trace.Fraction), fractionBits, name + " retail fraction bits");
            rig.CheckEqual(trace.SurfaceFlags, flags, name + " retail flags");
            rig.CheckEqual(hint, expectedHint, name + " retail primitive identity");
            rig.CheckEqual(trace.EntityNumber, entity, name + " world identity");
            rig.CheckEqual(trace.Normal.Z, entity != 0 && fractionBits != 0 ? 1.0f : 0.0f, name + " normal");
            rig.CheckEqual(trace.PartName, (ushort)254, name + " trace reset part name");
        }
        Vector3 top = new(0, 0, 20), bottom = new(0, 0, -20);
        Fixture("brush0 new", -1, [new(1, 0)], top, bottom, 1055182029, 3 << 20, 0, 1022);
        Fixture("hint0 reset", 0, [], top, bottom, 1065353216, 0, -1, 0);
        Fixture("brush1 cached", 1, [], top, bottom, 1051826586, 4 << 20, 1, 1022);
        Fixture("cached brush to closer tree", 1, [new(0, 0), new(1, 0)], top, bottom, 1049414861, 7 << 20, 2, 1022);
        Fixture("triangle new", -1, [new(0, 0)], top, bottom, 1049414861, 7 << 20, 2, 1022);
        Fixture("cached triangle no fresh flags", 2, [], top, bottom, 1049414861, 0, 2, 1022);
        int endpointHint = 2;
        var endpoint = T6VehiclePointTrace.Trace(clip, [], top, new(0, 0, 9), ref endpointHint);
        rig.CheckEqual((endpoint.Fraction, endpointHint, endpoint.EntityNumber, endpoint.Normal),
            (1f, 2, 0, Vector3.UnitZ), "retail successful cached triangle at endpoint retains hint and normal without entity contact");
        Fixture("new triangle backface", -1, [new(0, 0)], bottom, top, 1065353216, 0, -1, 0);
        Fixture("cached triangle backface", 2, [], bottom, top, 1060739482, 0, 2, 1022);
        Fixture("old hint misses outside bounds", 1, [new(1, 0), new(1, 1), new(0, 0)], new(40, 40, 20), new(40, 40, -20), 1065353216, 0, -1, 0);
        Fixture("startsolid", -1, [new(1, 0)], new(0, 0, 1), new(0, 0, 1), 0, 0, 0, 1022);

        rig.Check(Vector3.Distance(T6ServerGame.GroundClampWheel(new(30, 40, 0), 12, 0), new Vector3(6, 8, 0)) < 0.00001f, "actual wheel offset normalized to radius minus two");
        rig.CheckEqual(T6ServerGame.GroundClampWheel(new(30, 40, 0), 12, 2), new Vector3(30, 40, 0), "path flag retains authored wheel offset");
        float z = 100, velocity = 0;
        T6ServerGame.GroundIntegrateWheel(1, 10, ref z, ref velocity);
        rig.CheckEqual((z, velocity), (98f, -40f), "gravity integrates at 50ms while above contact");
        z = 11; velocity = 0;
        T6ServerGame.GroundIntegrateWheel(1, 10, ref z, ref velocity);
        rig.CheckEqual((z, velocity), (10f, 0f), "gravity crossing contact snaps and stops");
        z = 100; velocity = 12;
        T6ServerGame.GroundIntegrateWheel(0, 10, ref z, ref velocity);
        rig.CheckEqual((z, velocity), (10f, 0f), "initialization gravity zero snaps");
        Vector3[] wheels = [new(10, 5, 10), new(10, -5, 10), new(-10, 5, 10), new(-10, -5, 10), new(0, 5, 30), new(0, -5, 30)];
        T6ServerGame.GroundFitPlane(wheels.AsSpan(0, 4), 4, out Vector3 normal, out float d);
        rig.CheckEqual((normal, d), (Vector3.UnitZ, 10f), "four wheel plane");
        T6ServerGame.GroundFitPlane(wheels, 4, out normal, out d);
        rig.CheckEqual(d, 26f, "six wheel suspension can raise plane beyond first four");
        float tracked = T6ServerGame.GroundDiffTrackAngle(359, 1, 6, 0.05f);
        rig.Check(MathF.Abs(tracked - 0.4f) < 0.000001f, "angle tracking wraps shortest route");

        // Visitor cache must persist only while the requested swept bounds are strictly contained and mask covered.
        var cacheClip = new T6ClipMap
        {
            Planes = [new(Vector3.UnitX, 0, 0, 0)], Nodes = [new(0, -1, -1)],
            Leafs = [new(0, 0, 0, 0, new(-1000), new(1000), 0, 0)]
        };
        var visitor = new T6ProximityVisitor(new T6CollisionMap(cacheClip));
        visitor.Update(new(-1), new(1), 0x211, new(30));
        rig.CheckEqual((visitor.Mn, visitor.Mx), (new Vector3(-31), new Vector3(31)), "wheel cache retail 30-unit expansion");
        visitor.Prims.Add(new(1, 17));
        visitor.Update(new(-2), new(2), 0x211, new(30));
        rig.CheckEqual(visitor.Prims.Count, 1, "contained wheel query reuses primitives");
        visitor.Update(new(-2), new(2), 0x10211, new(30));
        rig.CheckEqual(visitor.Prims.Count, 0, "team contents mask expansion invalidates cache");
        visitor.Prims.Add(new(1, 17));
        visitor.Update(new(-33), new(2), 0x10211, new(30));
        rig.CheckEqual(visitor.Prims.Count, 0, "swept bounds leaving proximity invalidates cache");
    }
}
