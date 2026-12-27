using System.Numerics;
using T6.Content.LuiCod;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    // Replays GMissileDroneOracle.g.cs (Tests/WeaponOracle/drone_oracle.py: t6mp's own routines in unicorn) bit for bit:
    // the CRT's acosf / atanf (SseInverseTrig) and DroneSteering 008338d0 whole, with G_MissileTrace answered from the
    // case's recorded results and its arguments compared.
    [HudSuite("missile-drone-oracle")]
    static void MissileDroneOracle(T6HudRig rig)
    {
        var g = rig.Game;
        g.G_SetupWeaponDef();
        rig.RegisterServerDvars();
        using var isolation = rig.Isolate();
        static float F(uint bits) => BitConverter.UInt32BitsToSingle(bits);
        static uint B(float value) => BitConverter.SingleToUInt32Bits(value);

        int bad = 0;
        for (int i = 0; i < DroneAcosfOracle.Length; i += 2)
            if (B(SseInverseTrig.acosf(F(DroneAcosfOracle[i]))) != DroneAcosfOracle[i + 1] && ++bad <= 5)
                Console.WriteLine($"[missile-drone-oracle] acosf {DroneAcosfOracle[i]:x8}: {B(SseInverseTrig.acosf(F(DroneAcosfOracle[i]))):x8} expected {DroneAcosfOracle[i + 1]:x8}");
        rig.CheckEqual(bad, 0, $"__libm_sse2_acosf 00a75a0c bit-exact over {DroneAcosfOracle.Length / 2} inputs");
        bad = 0;
        for (int i = 0; i < DroneAtanfOracle.Length; i += 2)
            if (B(SseInverseTrig.atanf(F(DroneAtanfOracle[i]))) != DroneAtanfOracle[i + 1] && ++bad <= 5)
                Console.WriteLine($"[missile-drone-oracle] atanf {DroneAtanfOracle[i]:x8}: {B(SseInverseTrig.atanf(F(DroneAtanfOracle[i]))):x8} expected {DroneAtanfOracle[i + 1]:x8}");
        rig.CheckEqual(bad, 0, $"__libm_sse2_atanf 00a77c8f bit-exact over {DroneAtanfOracle.Length / 2} inputs");

        const int Missile = 200, Target = 201;
        uint missile = T6GameMemory.Ent(Missile), target = T6GameMemory.Ent(Target);
        uint[] owners = [T6GameMemory.Ent(202), T6GameMemory.Ent(T6GameMemory.ENTITYNUM_NONE)];
        var dvars = DroneOracleDvars.Select(name => g.Dvar(name) ?? throw new InvalidOperationException($"{name} is not registered")).ToArray();
        float[] saved = DroneOracleDvars.Select(g.DvarFloat).ToArray();
        int savedTime = g.level_time;
        int cases = DroneSteeringOracle.Length / DroneOracleRow, failures = 0, traced = 0;
        try
        {
            for (int c = 0; c < cases; ++c)
            {
                uint[] row = DroneSteeringOracle[(c * DroneOracleRow)..((c + 1) * DroneOracleRow)];
                Vector3 V(int at) => new(F(row[at]), F(row[at + 1]), F(row[at + 2]));
                foreach (uint e in new[] { missile, target, owners[0], owners[1] })
                    g.mem.Bytes(e, (int)T6GameMemory.GENTITY_SIZE).Clear();
                g.level_time = unchecked((int)row[0]);
                var def = new T6WeaponDef { guidedMissileType = 7, projIgnitionDelay = (int)row[2] };
                g.mem.I32(missile + GE.s_number) = Missile;
                g.mem.U8(missile + GE.s_pos) = (byte)row[8];
                g.WriteVector(missile + GE.s_pos + TrajectoryBase, V(9));
                g.WriteVector(missile + GE.s_pos + TrajectoryDelta, V(12));
                g.WriteVector(missile + GE.s_apos + TrajectoryBase, V(15));
                g.mem.U32(missile + GrenadeStateLaunchTime) = row[1];
                g.mem.U32(missile + (uint)GL.entityState_s.weapon) = row[7];
                g.WriteVector(missile + GE.r_currentOrigin, V(18));
                g.mem.U16(missile + GE.r_ownerNum) = (ushort)row[5];
                g.mem.U32(missile + GE.clipmask) = row[6];
                g.WriteVector(missile + RocketTargetOffset, V(21));
                g.mem.U32(missile + DroneStage) = row[3];
                g.mem.U32(missile + DroneDirectAttack) = row[4];
                g.mem.U16(missile + GL.gentity_t.missileTargetEnt) = Target + 1;
                g.WriteVector(target + GE.r_currentOrigin, V(24));
                g.WriteVector(target + GE.r_currentAngles, V(27));
                g.WriteVector(target + GE.s_pos + TrajectoryBase, V(30));
                g.WriteVector((row[5] != 0 ? owners[0] : owners[1]) + GE.s_pos + TrajectoryBase, V(33));
                for (int d = 0; d < dvars.Length; ++d)
                    g.Dvars.Dvar_SetFloatFromSource(dvars[d], F(row[36 + d]), DvarSetSource.Internal);
                var calls = new List<uint[]>();
                T6MissileTrace Trace(Vector3 start, Vector3 end, int passEntityNum, uint contentMask, uint weapon)
                {
                    calls.Add([B(start.X), B(start.Y), B(start.Z), B(end.X), B(end.Y), B(end.Z), (uint)passEntityNum, contentMask, weapon]);
                    int r = 61 + 6 * Math.Min(calls.Count - 1, 1);
                    return new T6MissileTrace { Normal = V(r), Fraction = F(row[r + 3]), HitType = (int)row[r + 4], StartSolid = row[r + 5] != 0 };
                }
                g.DroneMissileSteering(missile, def, Trace);
                var mismatches = new List<string>();
                void Same(uint actual, uint expected, string what)
                {
                    if (actual != expected) mismatches.Add($"{what} {actual:x8} expected {expected:x8}");
                }
                Same(g.mem.U8(missile + GE.s_pos), row[73], "trType");
                for (uint k = 0; k < 3; ++k)
                {
                    Same(g.mem.U32(missile + GE.s_pos + TrajectoryBase + 4 * k), row[74 + (int)k], $"pos.trBase[{k}]");
                    Same(g.mem.U32(missile + GE.s_pos + TrajectoryDelta + 4 * k), row[77 + (int)k], $"pos.trDelta[{k}]");
                    Same(g.mem.U32(missile + GE.s_apos + TrajectoryBase + 4 * k), row[80 + (int)k], $"apos.trBase[{k}]");
                }
                Same(g.mem.U32(missile + DroneStage), row[83], "climb stage");
                Same((uint)calls.Count, row[84], "G_MissileTrace calls");
                for (int t = 0; t < Math.Min(calls.Count, (int)row[84]); ++t)
                    for (int k = 0; k < 9; ++k)
                        Same(calls[t][k], row[85 + 9 * t + k], $"trace {t} argument {k}");
                if (calls.Count > 0) ++traced;
                if (mismatches.Count > 0 && ++failures <= 8)
                    Console.WriteLine($"[missile-drone-oracle] case {c} (stage {row[3]} direct {row[4]}): {string.Join("; ", mismatches)}");
            }
        }
        finally
        {
            for (int d = 0; d < dvars.Length; ++d)
                g.Dvars.Dvar_SetFloatFromSource(dvars[d], saved[d], DvarSetSource.Internal);
            g.level_time = savedTime;
        }
        rig.CheckEqual(failures, 0, $"DroneSteering 008338d0 bit-exact over {cases} cases ({traced} with avoidance traces)");
    }
}
