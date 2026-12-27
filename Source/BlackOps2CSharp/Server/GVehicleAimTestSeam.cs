using VH = T6.Game.GL.vehicle_t;
using VP = T6.Game.GL.vehicle_physic_t;

namespace T6.Game;

// Test seam of the vehicle aim / body code (GVehicleAimTests.cs): the private routines by the kind numbers of
// Tests/VehicleOracle/aim_oracle.py.
internal sealed partial class T6ServerGame
{
    /// <summary>Runs one routine as the oracle calls it. args / results are the oracle's u32 words (floats as bits).</summary>
    internal void TestVehicleAim(int kind, uint ent, int gunner, ReadOnlySpan<uint> args, Span<uint> results)
    {
        static float F(uint bits) => BitConverter.UInt32BitsToSingle(bits);
        static uint B(float value) => BitConverter.SingleToUInt32Bits(value);
        uint veh = VehicleOf(ent);
        switch (kind)
        {
            case 0:
                results[0] = B((float)VehAngleNormalize180X87(F(args[0])));
                break;
            case 1:
                results[0] = B(SpawnLibm.sinf(F(args[0])));
                break;
            case 2:
                BG_CalculateRotorArms(VehDefOf(veh), veh + VH.phys + VP.vel, veh + VH.phys + VP.angles, veh + VH.phys + VP.rotVel, ent, F(args[0]));
                break;
            case 3:
            {
                Span<float> dir = [F(args[0]), F(args[1]), F(args[2])];
                VEH_JoltBody(ent, dir, F(args[3]), F(args[4]), F(args[5]));
                break;
            }
            case 4:
                VEH_UpdateBody(ent, VehDefOf(veh));
                break;
            case 5:
                VEH_UpdateAim(ent);
                break;
            case 6:
                VEH_UpdateGunnerAim(ent, gunner);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(kind));
        }
    }
}
