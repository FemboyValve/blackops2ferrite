using System.Numerics;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    [HudSuite("rocket-heat-seeking")]
    static void RocketHeatSeeking(T6HudRig rig)
    {
        var g = rig.Game;
        using var isolation = rig.Isolate();
        uint missile = g.G_Spawn(), target = g.G_Spawn();
        try
        {
            g.EntHandle_SetEnt(missile + GL.gentity_t.missileTargetEnt, target);
            g.G_SetAngle(target, [0, 0, 0]);
            g.WriteVector(missile + RocketTargetOffset, Vector3.Zero);
            g.WriteVector(missile + GE.s_pos + TrajectoryBase, Vector3.Zero);
            g.mem.I32(missile + GE.s_pos + TrajectoryTime) = 0;
            g.level_time = 1000;
            var def = new T6WeaponDef { guidedMissileType = 8, iProjectileSpeed = 900 };
            // Full native dispatcher00837090 with real target transform and
            // DiffTrack004ba190; see missile_heat_seeking_client_oracle.py.
            var cases = new[]
            {
                (Point: new Vector3(1000, 200, 100), Velocity: new Vector3(900, 0, 0), Bits: new uint[] {1147029996,1118808442,1110419834}),
                (Point: new Vector3(-1000, -200, -100), Velocity: new Vector3(900, 0, 0), Bits: new uint[] {1093502144,3266292090,3257903482}),
                (Point: Vector3.Zero, Velocity: new Vector3(900, -200, 100), Bits: new uint[] {1138819072,3267887104,1112014848}),
                (Point: new Vector3(0, 0, 100), Velocity: new Vector3(0, 0, 899.9995f), Bits: new uint[] {0,0,1147207680}),
                (Point: new Vector3(1000, 200, 100), Velocity: Vector3.Zero, Bits: new uint[] {1138463706,1118808442,1110419834}),
            };
            foreach (var item in cases)
            {
                g.SetEntOrigin(target, item.Point);
                g.WriteVector(missile + GE.s_pos + TrajectoryDelta, item.Velocity);
                g.GuidedMissileSteering(missile, def);
                for (int axis = 0; axis < 3; ++axis)
                    rig.CheckEqual(g.mem.U32(missile + GE.s_pos + TrajectoryDelta + (uint)(axis * 4)),
                        item.Bits[axis], $"full client heat-seeking velocity axis {axis} at {item.Point}");
            }
            Vector3 initial = new(900, -200, 100);
            g.WriteVector(missile + GE.s_pos + TrajectoryDelta, initial);
            def.timeToAccelerate = 2;
            g.GuidedMissileSteering(missile, def);
            rig.CheckEqual(g.mem.F32(missile + GE.s_pos + TrajectoryDelta), initial.X,
                "heat-seeking preserves the actual acceleration delay gate");
            def.timeToAccelerate = 0;
            g.G_FreeEntity(target);
            target = 0;
            uint reused = g.G_Spawn();
            try
            {
                g.SetEntOrigin(reused, new(1000, 1000, 1000));
                g.GuidedMissileSteering(missile, def);
                rig.CheckEqual(g.mem.U16(missile + GL.gentity_t.missileTargetEnt), (ushort)0,
                    "retired heat-seeking target does not bind its recycled slot");
                rig.CheckEqual(g.mem.F32(missile + GE.s_pos + TrajectoryDelta), initial.X, "targetless heat-seeking preserves x");
                rig.CheckEqual(g.mem.F32(missile + GE.s_pos + TrajectoryDelta + 4), initial.Y, "targetless heat-seeking preserves y");
                rig.CheckEqual(g.mem.F32(missile + GE.s_pos + TrajectoryDelta + 8), initial.Z, "targetless heat-seeking preserves z");
            }
            finally { g.G_FreeEntity(reused); }
        }
        finally
        {
            if (target != 0) g.G_FreeEntity(target);
            g.G_FreeEntity(missile);
        }
    }
}
