using System.Numerics;
using VH = T6.Game.GL.vehicle_t;

namespace T6.Game;

// Test seam of the vehicle motion code (GVehicleMoveTests.cs): the private routines by the kind numbers of
// Tests/VehicleOracle/move_oracle.py.
internal sealed partial class T6ServerGame
{
    /// <summary>Runs one routine as the oracle calls it. args / results are the oracle's u32 words (floats as bits).</summary>
    internal int TestVehicleMove(int kind, uint ent, ReadOnlySpan<uint> args, Span<uint> results)
    {
        static float F(uint bits) => BitConverter.UInt32BitsToSingle(bits);
        static uint B(float value) => BitConverter.SingleToUInt32Bits(value);
        uint veh = VehicleOf(ent);
        Span<float> a = stackalloc float[3], b = stackalloc float[3], c = stackalloc float[3];
        switch (kind)
        {
            case 0:
                VEH_GetNewSpeedAndAccel(veh, F(args[0]), args[1] != 0, F(args[2]), out float newSpeed, out float accelMax);
                results[0] = B(newSpeed);
                results[1] = B(accelMax);
                return 0;
            case 1:
                results[0] = B(VEH_UpdateMove_CheckStop(veh, F(args[0])));
                return 0;
            case 2:
                VEH_ClipVelocity(new(F(args[0]), F(args[1]), F(args[2])), new(F(args[3]), F(args[4]), F(args[5])), out Vector3 clipped);
                results[0] = B(clipped.X);
                results[1] = B(clipped.Y);
                results[2] = B(clipped.Z);
                return 0;
            case 3:
                for (int i = 0; i < 3; ++i)
                {
                    a[i] = F(args[i]);
                    b[i] = F(args[3 + i]);
                }
                VEH_UpdateTiltForAcceleration(veh + VH.phys, VehDefOf(veh), a, b, F(args[6]), F(args[7]));
                return 0;
            case 4:
                for (int i = 0; i < 3; ++i)
                    a[i] = F(args[i]);
                VEH_UpdateMoveToGoalAircraft(c, ent, a);
                for (int i = 0; i < 3; ++i)
                    results[i] = B(c[i]);
                return 0;
            case 5:
                VEH_UpdateHover(ent);
                return 0;
            case 6:
                VEH_Update(ent);
                return 0;
            case 7:
                return VEH_HandleHeliLockHeight(ent);
            case 8:
            {
                MapVehicleAvoidNodes();
                int nodes = (int)args[5];
                for (int i = 0; i < nodes * 5; ++i)
                    mem.U32(VehAvoidNodesAddress + (uint)i * 4) = args[6 + i];
                mem.I32(VehNumAvoidNodesAddress) = nodes;
                for (int i = 0; i < 3; ++i)
                    a[i] = c[i] = F(args[i]);
                VEH_UpdateAvoidance(veh + VH.phys, a, F(args[3]), F(args[4]), c);
                mem.I32(VehNumAvoidNodesAddress) = 0;
                for (int i = 0; i < 3; ++i)
                    results[i] = B(c[i]);
                return 0;
            }
            case 100:
                VEH_UpdateAIMove(ent);
                return 0;
            default:
                throw new ArgumentOutOfRangeException(nameof(kind));
        }
    }

    /// <summary>The hud rig runs no G_InitGame: the level's "heli_height_lock" map entities through G_ParseSpawnVars and
    /// G_SpawnHeliHeightLock, as G_SpawnEntitiesFromString / G_CallSpawn do. The number of patches.</summary>
    internal int TestSpawnHeliHeightLocks()
    {
        G_ResetEntityParsePoint();
        while (G_ParseSpawnVars())
        {
            G_SpawnString("classname", "", out string? classname);
            if (classname == "heli_height_lock")
                G_SpawnHeliHeightLock();
        }
        G_ResetEntityParsePoint();
        return HeliHeightPatchCount;
    }

    /// <summary>s_phys ground of the vehicle slide move, for suites of G_SlideMove.</summary>
    internal bool TestVehicleSlideMove(uint ent, bool gravity, float frametime, out int bump) => VEH_SlideMove(ent, gravity, frametime, out bump);
}
