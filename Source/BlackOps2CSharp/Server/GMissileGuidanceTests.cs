using System.Numerics;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    [HudSuite("rocket-target-guidance")]
    static void RocketTargetGuidance(T6HudRig rig)
    {
        var g = rig.Game;
        g.G_SetupWeaponDef();
        rig.RegisterServerDvars();
        using var isolation = rig.Isolate();
        g.Missile_InitAttractors();
        uint weapon = g.G_GetWeaponForFullName("smaw_mp");
        uint missile = g.G_Spawn(), target = g.G_Spawn();
        try
        {
            g.mem.U32(missile + GL.entityState_s.weapon) = weapon;
            g.mem.U32(target + GL.entityState_s.weapon) = weapon;
            g.EntHandle_SetEnt(missile + GL.gentity_t.missileTargetEnt, target);
            g.level_time = 1000;
            g.SetEntOrigin(target, new(1000, 200, 100));
            g.G_SetAngle(target, [10, 30, 20]);
            g.WriteVector(missile + RocketTargetOffset, new(3, -4, 5));
            Vector3 transformed = g.GetMissileTargetPosition(missile);
            uint[] targetBits = [1148941007, 1128597435, 1120765063];
            rig.CheckEqual((uint)BitConverter.SingleToInt32Bits(transformed.X), targetBits[0], "client00832b30 rotated target-offset x bits");
            rig.CheckEqual((uint)BitConverter.SingleToInt32Bits(transformed.Y), targetBits[1], "client00832b30 rotated target-offset y bits");
            rig.CheckEqual((uint)BitConverter.SingleToInt32Bits(transformed.Z), targetBits[2], "client00832b30 rotated target-offset z bits");
            g.G_SetAngle(target, [0, 0, 0]);
            g.WriteVector(missile + RocketTargetOffset, Vector3.Zero);
            foreach (int kind in new[] { 1, 2 })
            foreach (var item in new[]
            {
                (Point: new Vector3(1000,200,100), Y: 1101004800u, Z: 1101004800u),
                (Point: new Vector3(1000,-200,-100), Y: 3248488448u, Z: 3248488448u),
                (Point: new Vector3(-1000,200,100), Y: 1101004800u, Z: 0u),
                (Point: new Vector3(0,0,500), Y: 1101004800u, Z: 0u),
            })
            {
                // Retail00837090 executed in full with these weapon-domain
                // values; only external definition/dvar lookup was provided.
                var def = new T6WeaponDef { guidedMissileType = kind, iProjectileSpeed = 900,
                    maxSteeringAccel = 400, timeToAccelerate = 0 };
                g.SetEntOrigin(target, item.Point);
                g.SetEntOrigin(missile, Vector3.Zero);
                g.WriteVector(missile + GE.s_pos + TrajectoryBase, Vector3.Zero);
                g.WriteVector(missile + GE.s_pos + TrajectoryDelta, new(900, 0, 0));
                g.mem.I32(missile + GE.s_pos + TrajectoryTime) = 0;
                g.mem.I32(missile + GE.s_pos + TrajectoryDuration) = 0;
                g.GuidedMissileSteering(missile, def);
                rig.CheckEqual(g.mem.U32(missile + GE.s_pos + TrajectoryDelta), 1147207680u, "full client guidance forward velocity bits");
                rig.CheckEqual(g.mem.U32(missile + GE.s_pos + TrajectoryDelta + 4), item.Y, "full client guidance lateral velocity bits");
                uint z = kind == 1 ? item.Z : item.Point.X == 0 ? 0u : 1065353216u;
                rig.CheckEqual(g.mem.U32(missile + GE.s_pos + TrajectoryDelta + 8), z, "full client guidance vertical velocity bits with authored hellfire up-accel20");
                if (kind == 2 && item.Point.X != 0)
                {
                    g.mem.I32(missile + GE.s_pos + TrajectoryDuration) = 1;
                    g.WriteVector(missile + GE.s_pos + TrajectoryDelta, new(900, 0, 0));
                    g.GuidedMissileSteering(missile, def);
                    rig.CheckEqual(g.mem.U32(missile + GE.s_pos + TrajectoryDelta + 8), item.Z,
                        "hellfire tracking phase uses actual vertical target steering");
                }
            }
            // No-target sidewinder is a real early return; unsupported typed
            // guidance still cannot silently borrow the lock-on algorithm.
            foreach (int kind in new[] { 5, 6 })   // the javelin (3) / drone (7) are ported: suites missile-javelin-oracle / missile-drone-oracle
            {
                bool rejected = false;
                try { g.GuidedMissileSteering(missile, new T6WeaponDef { guidedMissileType = kind }); }
                catch (T6GameTrap error) when (error.Address == 0x00837090) { rejected = true; }
                rig.Check(rejected, $"unported guidance type {kind} remains explicit");
            }
            g.G_FreeEntity(target);
            target = 0;
            rig.CheckEqual(g.mem.U16(missile + GL.gentity_t.missileTargetEnt), (ushort)0,
                "owned missile target handle retires before the entity slot can be reused");
            uint before = g.mem.U32(missile + GE.s_pos + TrajectoryDelta);
            g.GuidedMissileSteering(missile, new T6WeaponDef { guidedMissileType = 1 });
            rig.CheckEqual(g.mem.U32(missile + GE.s_pos + TrajectoryDelta), before,
                "real target retirement enters the source targetless return");
        }
        finally
        {
            if (target != 0) g.G_FreeEntity(target);
            g.G_FreeEntity(missile);
        }
    }
}
