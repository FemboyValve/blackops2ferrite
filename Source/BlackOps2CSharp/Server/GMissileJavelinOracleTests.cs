using System.Numerics;
using T6.Content.LuiCod;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    // Replays GMissileJavelinOracle.g.cs (Tests/WeaponOracle/javelin_oracle.py: t6mp's JavelinSteering 00834000 run whole
    // in unicorn) bit for bit: the trajectory type, base, delta, the angles and the climb stage after one step.
    [HudSuite("missile-javelin-oracle")]
    static void MissileJavelinOracle(T6HudRig rig)
    {
        var g = rig.Game;
        g.G_SetupWeaponDef();
        rig.RegisterServerDvars();
        using var isolation = rig.Isolate();
        static float F(uint bits) => BitConverter.UInt32BitsToSingle(bits);

        const int Missile = 200, Target = 201;
        uint missile = T6GameMemory.Ent(Missile), target = T6GameMemory.Ent(Target);
        uint[] owners = [T6GameMemory.Ent(202), T6GameMemory.Ent(T6GameMemory.ENTITYNUM_NONE)];
        var dvars = JavelinOracleDvars.Select(name => g.Dvar(name) ?? throw new InvalidOperationException($"{name} is not registered")).ToArray();
        float[] saved = JavelinOracleDvars.Select(g.DvarFloat).ToArray();
        int savedTime = g.level_time;
        int cases = JavelinSteeringOracle.Length / JavelinOracleRow, failures = 0, turned = 0;
        try
        {
            for (int c = 0; c < cases; ++c)
            {
                uint[] row = JavelinSteeringOracle[(c * JavelinOracleRow)..((c + 1) * JavelinOracleRow)];
                Vector3 V(int at) => new(F(row[at]), F(row[at + 1]), F(row[at + 2]));
                foreach (uint e in new[] { missile, target, owners[0], owners[1] })
                    g.mem.Bytes(e, (int)T6GameMemory.GENTITY_SIZE).Clear();
                g.level_time = unchecked((int)row[0]);
                var def = new T6WeaponDef { guidedMissileType = 3, projIgnitionDelay = (int)row[2] };
                g.mem.I32(missile + GE.s_number) = Missile;
                g.mem.U8(missile + GE.s_pos) = (byte)row[7];
                g.WriteVector(missile + GE.s_pos + TrajectoryBase, V(8));
                g.WriteVector(missile + GE.s_pos + TrajectoryDelta, V(11));
                g.WriteVector(missile + GE.s_apos + TrajectoryBase, V(14));
                g.mem.U32(missile + GrenadeStateLaunchTime) = row[1];
                g.mem.U32(missile + (uint)GL.entityState_s.weapon) = row[6];
                g.WriteVector(missile + GE.r_currentOrigin, V(17));
                g.mem.U16(missile + GE.r_ownerNum) = (ushort)row[5];
                g.WriteVector(missile + RocketTargetOffset, V(20));
                g.mem.U32(missile + DroneStage) = row[3];
                g.mem.U32(missile + DroneDirectAttack) = row[4];
                g.mem.U16(missile + GL.gentity_t.missileTargetEnt) = Target + 1;
                g.WriteVector(target + GE.r_currentOrigin, V(23));
                g.WriteVector(target + GE.r_currentAngles, V(26));
                g.WriteVector(target + GE.s_pos + TrajectoryBase, V(29));
                g.WriteVector((row[5] != 0 ? owners[0] : owners[1]) + GE.s_pos + TrajectoryBase, V(32));
                for (int d = 0; d < dvars.Length; ++d)
                    g.Dvars.Dvar_SetFloatFromSource(dvars[d], F(row[35 + d]), DvarSetSource.Internal);
                int output = 35 + dvars.Length;
                g.JavelinMissileSteering(missile, def);
                var mismatches = new List<string>();
                void Same(uint actual, uint expected, string what)
                {
                    if (actual != expected) mismatches.Add($"{what} {actual:x8} expected {expected:x8}");
                }
                Same(g.mem.U8(missile + GE.s_pos), row[output], "trType");
                for (uint k = 0; k < 3; ++k)
                {
                    Same(g.mem.U32(missile + GE.s_pos + TrajectoryBase + 4 * k), row[output + 1 + (int)k], $"pos.trBase[{k}]");
                    Same(g.mem.U32(missile + GE.s_pos + TrajectoryDelta + 4 * k), row[output + 4 + (int)k], $"pos.trDelta[{k}]");
                    Same(g.mem.U32(missile + GE.s_apos + TrajectoryBase + 4 * k), row[output + 7 + (int)k], $"apos.trBase[{k}]");
                }
                Same(g.mem.U32(missile + DroneStage), row[output + 10], "climb stage");
                if (row[output + 4] != row[11] || row[output + 5] != row[12] || row[output + 6] != row[13]) ++turned;
                if (mismatches.Count > 0 && ++failures <= 8)
                    Console.WriteLine($"[missile-javelin-oracle] case {c} (stage {row[3]} direct {row[4]}): {string.Join("; ", mismatches)}");
            }
        }
        finally
        {
            for (int d = 0; d < dvars.Length; ++d)
                g.Dvars.Dvar_SetFloatFromSource(dvars[d], saved[d], DvarSetSource.Internal);
            g.level_time = savedTime;
        }
        rig.CheckEqual(failures, 0, $"JavelinSteering 00834000 bit-exact over {cases} cases ({turned} with a new velocity)");
    }
}
