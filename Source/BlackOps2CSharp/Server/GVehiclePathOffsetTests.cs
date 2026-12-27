using System.Buffers.Binary;
using System.Text.Json;
using T6.Content.Gsc;
using VD = T6.Content.Loader.L.VehicleDef;
using VH = T6.Game.GL.vehicle_t;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    internal void TestVehiclePathOffset(uint veh, Span<float> origin, Span<float> angles)
        => VEH_UpdatePathOffset(veh, VehDefOf(veh), origin, angles);
}

internal static class GVehiclePathOffsetTests
{
    public sealed record FixtureSet(string ImageSha256, Fixture[] Cases, PathMoveFixture[] PathMoves);
    public sealed record PathMoveFixture(float[] NodeOrigin, float[] NodeAngles, float[] Destination,
        float[] DestinationAngles, uint[] MatrixBits);
    public sealed record Fixture(string Name, short Type, string Before, string After,
        float[] Origin, float[] Angles, bool WithAngles, uint[] OriginBits, uint[] AnglesBits,
        uint Seed, uint SeedAfter);

    [HudSuite("vehicle-path-offset-methods")]
    static void Methods(T6HudRig rig)
    {
        string path = Environment.GetEnvironmentVariable("T6_VEHICLE_PATH_OFFSET_ORACLE")
            ?? throw new FileNotFoundException("Set T6_VEHICLE_PATH_OFFSET_ORACLE to the unchanged ZM capture.");
        FixtureSet fixtures = JsonSerializer.Deserialize<FixtureSet>(File.ReadAllText(path))!;
        T6ServerGame g = rig.Game;
        GVehicleSpawnTests.Prepare(rig);
        g.TestAddVehicleNodeFields();
        uint ent = g.G_Spawn(), veh = g.TestAllocVehicle(ent, "heli_ai_mp");
        var self = new T6HudRig.EntityArg(g.mem.I32(ent + GE.s_number));
        int priorCount = g.VehNumNodes;
        if (priorCount == 0)
            g.TestSpawnVehicleNode(false, ("classname", "info_vehicle_node"), ("targetname", "offset_method_fixture"));
        uint node = g.VP_GetNode(0);
        byte[] savedNode = g.mem.Bytes(node, GL.vehicle_node_t.Size).ToArray();
        try
        {
            foreach (PathMoveFixture f in fixtures.PathMoves)
            {
                for (uint i = 0; i < 3; ++i)
                {
                    g.mem.F32(node + GL.vehicle_node_t.origin + i * 4) = f.NodeOrigin[(int)i];
                    g.mem.F32(node + GL.vehicle_node_t.angles + i * 4) = f.NodeAngles[(int)i];
                }
                g.mem.I32(veh + VH.pathOffsetFlags) = 6;
                rig.CheckResult(rig.CallMethod(0x006053d0, self, new T6HudRig.EntityArg(0, 3),
                    new T6HudRig.VectorArg(f.Destination[0], f.Destination[1], f.Destination[2]),
                    new T6HudRig.VectorArg(f.DestinationAngles[0], f.DestinationAngles[1], f.DestinationAngles[2])), "none",
                    "pathmove runs the real script method with a real class3 node object");
                rig.CheckEqual(g.mem.I32(veh + VH.pathOffsetFlags), 7, "pathmove retains independent fixed/variable arms");
                for (uint i = 0; i < 12; ++i)
                    rig.CheckEqual(g.mem.U32(veh + VH.pathOffsetTransform + i * 4), f.MatrixBits[i],
                        $"pathmove transform[{i}] matches unchanged ZM angle/inverse/multiply helpers");
            }
            g.mem.I32(veh + VH.pathOffsetFlags) = 5;
            rig.CheckResult(rig.CallMethod(0x005a4920, self, new T6HudRig.VectorArg(1, 2, 3)), "none", "pathfixedoffset producer");
            rig.CheckResult(rig.CallMethod(0x006f1bb0, self), "vector:(1, 2, 3)", "fixed getter returns the real producer state");
            rig.CheckResult(rig.CallMethod(0x00536530, self), "none", "fixed clear");
            rig.CheckEqual(g.mem.I32(veh + VH.pathOffsetFlags), 5, "fixed clear retains move and variable flags");
            rig.CheckResult(rig.CallMethod(0x006f1bb0, self), "vector:(0, 0, 0)", "fixed getter hides disabled stored offset");
            rig.CheckEqual(g.mem.F32(veh + VH.pathFixedOffset), 1.0f, "fixed clear preserves stored coordinates");
            // Capture the old curve at its real endpoint, rather than restarting from an invented zero.
            g.mem.F32(veh + VH.pathVariableOffsetRate) = 1.0f;
            g.mem.F32(veh + VH.pathVariableOffsetTime) = 1.0f;
            for (uint i = 0; i < 3; ++i)
            {
                g.mem.F32(veh + VH.pathVariableOffsetTargetPrev + i * 4) = -100.0f;
                g.mem.F32(veh + VH.pathVariableOffsetTarget + i * 4) = 10.0f + i;
            }
            GscRandom.G_srand(12345);
            rig.CheckResult(rig.CallMethod(0x006807c0, self, new T6HudRig.VectorArg(0, 0, 0), 2.5f), "none", "variable producer retains continuity and reads authored rate");
            rig.CheckEqual(g.mem.F32(veh + VH.pathVariableOffsetRate), 2.5f, "real argument1 becomes variable rate");
            rig.CheckEqual(g.mem.F32(veh + VH.pathVariableOffsetTime), 0.0f, "new variable cycle starts at zero time");
            for (uint i = 0; i < 3; ++i)
            {
                rig.CheckEqual(g.mem.F32(veh + VH.pathVariableOffsetTargetPrev + i * 4), 10.0f + i, "old curve endpoint becomes new previous target");
                rig.CheckEqual(g.mem.F32(veh + VH.pathVariableOffsetTarget + i * 4), 0.0f, "zero amplitude produces actual zero target");
            }
            uint randomAfter = 12345;
            for (int i = 0; i < 3; ++i) randomAfter = unchecked(randomAfter * 0x343fdu + 0x269ec3u);
            rig.CheckEqual((uint)GscRandom.G_rand(), unchecked(randomAfter * 0x343fdu + 0x269ec3u) >> 17, "producer uses three draws of the shared random owner even with zero amplitude");
            rig.CheckResult(rig.CallMethod(0x004aba00, self), "none", "variable clear");
            rig.CheckEqual(g.mem.I32(veh + VH.pathOffsetFlags), 1, "variable clear preserves transform arm");
            rig.CheckResult(rig.CallMethod(0x0058e440, self), "vector:(0, 0, 0)", "variable getter after clear");
            rig.CheckResult(rig.CallMethod(0x005af8e0, self), "none", "transform clear");
            rig.CheckEqual(g.mem.I32(veh + VH.pathOffsetFlags), 0, "independent arms all cleared");
            rig.CheckResult(rig.CallMethod(0x006053d0, self, new T6HudRig.EntityArg(0), new T6HudRig.VectorArg(0, 0, 0), new T6HudRig.VectorArg(0, 0, 0)),
                "error:Not a vehicle node", "pathmove rejects a normal entity parameter before setting its transform flag");
            rig.CheckEqual(g.mem.I32(veh + VH.pathOffsetFlags), 0, "invalid node leaves flags untouched");
            rig.CheckResult(rig.CallMethod(0x005a4920, self, 4), "error:type int is not a vector", "fixed offset malformed parameter");
            rig.CheckEqual(g.mem.I32(veh + VH.pathOffsetFlags), 2, "retail sets fixed flag before argument conversion fails");
        }
        finally
        {
            savedNode.CopyTo(g.mem.Bytes(node, savedNode.Length));
            if (priorCount == 0) g.TestFreeVehiclePaths();
            g.G_FreeEntity(ent);
        }
    }

    [HudSuite("vehicle-path-offset")]
    static void Run(T6HudRig rig)
    {
        string path = Environment.GetEnvironmentVariable("T6_VEHICLE_PATH_OFFSET_ORACLE")
            ?? throw new FileNotFoundException("Run Tests/VehicleOracle/path_offset_oracle.py and set T6_VEHICLE_PATH_OFFSET_ORACLE to its JSON output.");
        FixtureSet fixtures = JsonSerializer.Deserialize<FixtureSet>(File.ReadAllText(path))
            ?? throw new InvalidDataException("Path offset oracle fixture is empty.");
        rig.Check(fixtures.ImageSha256 == "293647b8c9adac63a54eb21f1add24ca5aee8c0219814409b6c84c4bf457e2ce" && fixtures.Cases.Length == 260,
            "authenticated unchanged ZM owner with all offset combinations, ground/plane/boat/heli, NULL angles and full random-cycle coverage");
        T6ServerGame g = rig.Game;
        GVehicleSpawnTests.Prepare(rig);
        uint ent = g.G_Spawn(), veh = g.TestAllocVehicle(ent, "heli_ai_mp"), def = g.VehDefOf(veh);
        var z = g.Database.Memory;
        byte[] savedVehicle = g.mem.Bytes(veh, VH.Size).ToArray(), savedDef = z.Span(def, VD.Size).ToArray();
        short defIndex = g.mem.I16(veh + VH.defIndex);
        try
        {
            foreach (Fixture f in fixtures.Cases)
            {
                byte[] before = Convert.FromBase64String(f.Before), expected = Convert.FromBase64String(f.After);
                BinaryPrimitives.WriteInt16LittleEndian(expected.AsSpan(VH.defIndex), defIndex);
                before.CopyTo(g.mem.Bytes(veh, before.Length));
                g.mem.I16(veh + VH.defIndex) = defIndex;
                BinaryPrimitives.WriteInt16LittleEndian(z.Span(def + VD.type, 2), f.Type);
                GscRandom.G_srand(f.Seed);
                float[] origin = (float[])f.Origin.Clone(), angles = (float[])f.Angles.Clone();
                g.TestVehiclePathOffset(veh, origin, f.WithAngles ? angles.AsSpan() : Span<float>.Empty);
                ReadOnlySpan<byte> actual = g.mem.Bytes(veh, expected.Length);
                int first = -1;
                for (int i = 0; i < expected.Length; ++i)
                    if (actual[i] != expected[i]) { first = i; break; }
                rig.Check(first < 0, $"{f.Name}: entire vehicle matches unchanged ZM bytes; first differing offset {first:x}");
                for (int i = 0; i < 3; ++i)
                {
                    rig.CheckEqual(BitConverter.SingleToUInt32Bits(origin[i]), f.OriginBits[i], $"{f.Name}: output origin[{i}] bits");
                    rig.CheckEqual(BitConverter.SingleToUInt32Bits(angles[i]), f.AnglesBits[i], $"{f.Name}: output angles[{i}] bits");
                }
                rig.CheckEqual((uint)GscRandom.G_rand(), unchecked(f.SeedAfter * 0x343fdu + 0x269ec3u) >> 17,
                    $"{f.Name}: shared server/script random stream consumption");
            }
        }
        finally
        {
            savedDef.CopyTo(z.Span(def, VD.Size));
            savedVehicle.CopyTo(g.mem.Bytes(veh, VH.Size));
            g.G_FreeEntity(ent);
        }
    }
}
