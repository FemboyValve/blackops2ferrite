using System.Text.Json;
using VD = T6.Content.Loader.L.VehicleDef;
using VH = T6.Game.GL.vehicle_t;
using VP = T6.Game.GL.vehicle_physic_t;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    internal void TestVehiclePathFollow(uint veh, ReadOnlySpan<float> origin, ReadOnlySpan<float> angles, bool autoTilt, float overrideAccel)
        => VEH_UpdatePathFollow(veh + VH.phys, VehDefOf(veh), origin, angles, autoTilt, overrideAccel);

    internal void TestVehiclePathTransition(uint veh, Span<float> origin, Span<float> angles)
        => VEH_UpdatePathTransition(veh, origin, angles);
}

internal static class GVehiclePathMotionTests
{
    public sealed record FixtureSet(string ImageSha256, Fixture[] Cases);
    public sealed record Fixture(string Name, int Kind, short Type, float[] Fields, string Before, string After,
        float[] Origin, float[] Angles, bool Auto, float Override, float[] OriginAfter, float[] AnglesAfter);

    [HudSuite("vehicle-path-motion")]
    static void Run(T6HudRig rig)
    {
        string path = Environment.GetEnvironmentVariable("T6_VEHICLE_PATH_MOTION_ORACLE")
            ?? throw new FileNotFoundException("Run Tests/VehicleOracle/path_motion_oracle.py and set T6_VEHICLE_PATH_MOTION_ORACLE to its JSON output.");
        FixtureSet fixtures = JsonSerializer.Deserialize<FixtureSet>(File.ReadAllText(path))
            ?? throw new InvalidDataException("Path motion oracle fixture is empty.");
        rig.Check(fixtures.ImageSha256.Length == 64 && fixtures.Cases.Length >= 176, "authenticated retail receipt with complete type/tilt/transition coverage");
        T6ServerGame g = rig.Game;
        GVehicleSpawnTests.Prepare(rig);
        uint ent = g.G_Spawn(), veh = g.TestAllocVehicle(ent, "heli_ai_mp"), def = g.VehDefOf(veh);
        var z = g.Database.Memory;
        byte[] savedVehicle = g.mem.Bytes(veh, VH.Size).ToArray(), savedDef = z.Span(def, VD.Size).ToArray();
        short defIndex = g.mem.I16(veh + VH.defIndex);
        int[] fields = [VD.maxSpeed, VD.maxSpeedVertical, VD.accel, VD.rotRate, VD.rotAccel,
            VD.maxBodyPitch, VD.maxBodyRoll, VD.tiltFromAcceleration, VD.tiltFromAcceleration + 4];
        try
        {
            foreach (Fixture f in fixtures.Cases)
            {
                byte[] before = Convert.FromBase64String(f.Before), expected = Convert.FromBase64String(f.After);
                // The retail scratch registry uses slot zero; preserve the actual managed registry slot.
                System.Buffers.Binary.BinaryPrimitives.WriteInt16LittleEndian(expected.AsSpan(VH.defIndex), defIndex);
                before.CopyTo(g.mem.Bytes(veh, before.Length));
                g.mem.I16(veh + VH.defIndex) = defIndex;
                System.Buffers.Binary.BinaryPrimitives.WriteInt16LittleEndian(z.Span(def + VD.type, 2), f.Type);
                for (int i = 0; i < fields.Length; ++i)
                    z.W32(def + (uint)fields[i], BitConverter.SingleToUInt32Bits(f.Fields[i]));
                float[] origin = (float[])f.Origin.Clone(), angles = (float[])f.Angles.Clone();
                if (f.Kind == 0)
                    g.TestVehiclePathFollow(veh, origin, angles, f.Auto, f.Override);
                else if (f.Kind == 1)
                    g.TestVehiclePathTransition(veh, origin, angles);
                else
                    throw new InvalidDataException($"Unknown path oracle owner {f.Kind}");
                ReadOnlySpan<byte> actual = g.mem.Bytes(veh, expected.Length);
                int first = -1;
                for (int i = 0; i < expected.Length; ++i)
                    if (actual[i] != expected[i]) { first = i; break; }
                rig.Check(first < 0, $"{f.Name}: entire vehicle matches unchanged retail bytes; first differing offset {first:x}");
                for (int i = 0; i < 3; ++i)
                {
                    rig.CheckEqual(BitConverter.SingleToUInt32Bits(origin[i]), BitConverter.SingleToUInt32Bits(f.OriginAfter[i]), $"{f.Name}: output origin[{i}] bits");
                    rig.CheckEqual(BitConverter.SingleToUInt32Bits(angles[i]), BitConverter.SingleToUInt32Bits(f.AnglesAfter[i]), $"{f.Name}: output angles[{i}] bits");
                }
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
