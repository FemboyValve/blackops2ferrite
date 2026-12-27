using System.Numerics;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    [HudSuite("scorestreak-hellstorm")]
    static void ScorestreakHellstormSuite(T6HudRig rig)
    {
        T6ServerGame g = rig.Game;
        g.G_SetupWeaponDef();
        rig.RegisterServerDvars();
        using var isolate = rig.Isolate();

        rig.ConnectPlayer(0, 1);
        rig.ConnectPlayer(1, 2);
        static T6HudRig.EntityArg Arg(uint ent) => new(T6GameMemory.EntNum(ent));

        uint p0 = T6GameMemory.Ent(0);
        uint p1 = T6GameMemory.Ent(1);
        uint client0 = g.mem.U32(p0 + GE.client);

        uint weapon = g.G_GetWeaponForFullName("smaw_mp");
        T6WeaponDef def = g.WeaponDefs.Def(weapon);
        int savedGuided = def.guidedMissileType;

        uint missile = g.G_Spawn();
        uint nonMissile = g.G_Spawn();
        uint freedEnt = g.G_Spawn();
        g.G_FreeEntity(freedEnt);

        try
        {
            // ---- Parameter & entity validation for linktomissile (0x005f4860) ----
            rig.CheckResult(rig.CallMethod(0x005f4860, Arg(nonMissile), Arg(missile)),
                $"error:entity {T6GameMemory.EntNum(nonMissile)} is not a player",
                "linktomissile rejects non-player receiver");

            rig.CheckResult(rig.CallMethod(0x005f4860, Arg(p0)),
                "error:LinkToMissile(): invalid arguments",
                "linktomissile rejects 0 arguments");

            rig.CheckResult(rig.CallMethod(0x005f4860, Arg(p0), Arg(freedEnt)),
                "error:LinkToMissile(): entity is invalid",
                "linktomissile rejects freed entity");

            g.mem.U16(nonMissile + GE.s_eType) = 1;
            rig.CheckResult(rig.CallMethod(0x005f4860, Arg(p0), Arg(nonMissile)),
                "error:LinkToMissile(): entity is not a missile",
                "linktomissile rejects non-missile eType");

            g.mem.U16(missile + GE.s_eType) = 4;
            g.mem.U32(missile + (uint)GL.entityState_s.weapon) = weapon;
            g.EntHandle_SetEnt(missile + GE.r_ownerNum, 0);
            rig.CheckResult(rig.CallMethod(0x005f4860, Arg(p0), Arg(missile)),
                "error:LinkToMissile(): missile entity has no owner",
                "linktomissile rejects missile without owner");

            g.EntHandle_SetEnt(missile + GE.r_ownerNum, p1);
            rig.CheckResult(rig.CallMethod(0x005f4860, Arg(p0), Arg(missile)),
                "error:LinkToMissile(): missile entity owner is not this player",
                "linktomissile rejects missile owned by another player");

            g.EntHandle_SetEnt(missile + GE.r_ownerNum, p0);
            def.guidedMissileType = T6GuidedMissile.MISSILE_GUIDANCE_SIDEWINDER;
            rig.CheckResult(rig.CallMethod(0x005f4860, Arg(p0), Arg(missile)),
                "error:LinkToMissile(): only supported for hellfire missile guidance",
                "linktomissile rejects non-hellfire guidance");

            // ---- Valid linktomissile(missile) (1 arg: boost flag cleared) ----
            def.guidedMissileType = T6GuidedMissile.MISSILE_GUIDANCE_HELLFIRE;
            g.mem.U8(missile + MissileFlags) = 1; // pre-set bit 0 to confirm 1-arg call clears it
            rig.CheckResult(rig.CallMethod(0x005f4860, Arg(p0), Arg(missile)),
                "none",
                "linktomissile(missile) succeeds for owned hellfire missile");
            rig.Check((g.mem.U32(client0 + (uint)GL.playerState_s.eFlags2) & EntityFlags2.LinkedControl) != 0,
                "linktomissile sets ps.eFlags2 LinkedControl (0x10000000)");
            rig.CheckEqual((int)g.mem.I16(client0 + (uint)GL.playerState_s.viewlocked_entNum),
                g.mem.I32(missile + GE.s_number),
                "linktomissile sets ps.viewlocked_entNum to missile entity number");
            rig.CheckEqual((int)(g.mem.U8(missile + MissileFlags) & 1), 0,
                "linktomissile with 1 arg clears missile.flags bit 0");
            rig.Check(g.IsMissileClientControlled(missile),
                "IsMissileClientControlled returns true after linktomissile");

            // ---- Already linked rejection ----
            rig.CheckResult(rig.CallMethod(0x005f4860, Arg(p0), Arg(missile)),
                "error:LinkToMissile(): player's controls are already linked",
                "linktomissile rejects already-linked player");

            // ---- unlinkfrommissile (0x0061f640) ----
            rig.CheckResult(rig.CallMethod(0x0061f640, Arg(p0)),
                "none",
                "unlinkfrommissile succeeds when linked");
            rig.Check((g.mem.U32(client0 + (uint)GL.playerState_s.eFlags2) & EntityFlags2.LinkedControl) == 0,
                "unlinkfrommissile clears ps.eFlags2 LinkedControl");
            rig.CheckEqual((int)g.mem.I16(client0 + (uint)GL.playerState_s.viewlocked_entNum),
                0x3ff,
                "unlinkfrommissile resets ps.viewlocked_entNum to 0x3ff");
            rig.Check(!g.IsMissileClientControlled(missile),
                "IsMissileClientControlled returns false after unlinkfrommissile");

            rig.CheckResult(rig.CallMethod(0x0061f640, Arg(p0)),
                "error:UnlinkFromMissile(): player is not linked to a missile",
                "unlinkfrommissile errors when not linked");

            // ---- Valid linktomissile(missile, 1) (2 args: boostable flag set) ----
            rig.CheckResult(rig.CallMethod(0x005f4860, Arg(p0), Arg(missile), 1),
                "none",
                "linktomissile(missile, 1) succeeds");
            rig.CheckEqual((int)(g.mem.U8(missile + MissileFlags) & 1), 1,
                "linktomissile(missile, 1) sets missile.flags bit 0");

            // ---- MissileTrajectoryClientControlled: cruise, boost, coasting ----
            g.mem.I32(missile + GE.clipmask) = 0x280e893;
            g.WriteVector(missile + GE.s_apos + TrajectoryBase, new Vector3(0f, 0f, 0f));
            g.WriteVector(missile + GE.s_pos + TrajectoryBase, new Vector3(0f, 0f, 1000f));
            g.WriteVector(missile + GE.s_pos + TrajectoryDelta, new Vector3(2000f, 0f, 0f));
            g.mem.U32(client0 + GC.sess_cmd + (uint)GL.usercmd_s.button_bits) = 0u;

            Span<float> next = stackalloc float[3];
            g.MissileTrajectoryClientControlled(missile, next, p0);
            rig.CheckEqual(g.mem.I32(missile + GE.clipmask) & 0x800, 0,
                "MissileTrajectoryClientControlled clears clipmask bit 0x800");
            rig.CheckEqual(g.mem.F32(missile + GE.s_pos + TrajectoryDelta), 2100f,
                "cruise step accelerates forward speed by +100 toward 3000");
            rig.CheckEqual(next[0], 105f,
                "cruise step advances trBase by trDelta * 0.05");

            // Boost button (bit 20) triggers 6000 u/s boost and sets missile.flags bit 2 (0x4)
            g.mem.U32(client0 + GC.sess_cmd + (uint)GL.usercmd_s.button_bits) = 1u << 20;
            g.MissileTrajectoryClientControlled(missile, next, p0);
            rig.CheckEqual(g.mem.F32(missile + GE.s_pos + TrajectoryDelta), 6000f,
                "boost step jumps forward speed to 6000");
            rig.Check((g.mem.U8(missile + MissileFlags) & 4) != 0,
                "boost step sets missile.flags bit 2 (boosted)");

            // Coasting (flag 8) drops speed to 750 and clears boostable bit 0
            g.mem.U8(missile + MissileFlags) |= 8;
            g.MissileTrajectoryClientControlled(missile, next, p0);
            rig.CheckEqual(g.mem.F32(missile + GE.s_pos + TrajectoryDelta), 750f,
                "coasting step sets forward speed to 750");
            rig.CheckEqual((int)(g.mem.U8(missile + MissileFlags) & 1), 0,
                "coasting step clears missile.flags bit 0");

            // ---- UpdateClientControlledMissile (BG_UpdateClientControlledMissile) ----
            g.WriteVector(missile + GE.s_apos + TrajectoryBase, new Vector3(45f, 0f, 0f));
            g.mem.U8(client0 + GC.sess_cmd + (uint)GL.usercmd_s.pitchmove) = unchecked((byte)(sbyte)127);
            g.mem.U8(client0 + GC.sess_cmd + (uint)GL.usercmd_s.yawmove) = 0;
            g.mem.I16(client0 + GC.sess_cmd + (uint)GL.usercmd_s.lastInput) = 1; // PC mouse rate (35 deg/s)
            g.UpdateClientControlledMissile(client0, 50);
            float updatedPitch = g.mem.F32(missile + GE.s_apos + TrajectoryBase);
            rig.Check(updatedPitch < 45f && updatedPitch >= 1f,
                "UpdateClientControlledMissile steers pitch and stays within [1, 87]");
            rig.CheckEqual(g.mem.F32(missile + GE.r_currentAngles), updatedPitch,
                "UpdateClientControlledMissile syncs r.currentAngles with apos.trBase");

            // Pitch clamp lower bound (1.0 deg)
            g.WriteVector(missile + GE.s_apos + TrajectoryBase, new Vector3(1.5f, 0f, 0f));
            g.mem.U8(client0 + GC.sess_cmd + (uint)GL.usercmd_s.pitchmove) = unchecked((byte)(sbyte)127);
            g.UpdateClientControlledMissile(client0, 100);
            rig.CheckEqual(g.mem.F32(missile + GE.s_apos + TrajectoryBase), 1.0f,
                "UpdateClientControlledMissile clamps minimum pitch to 1.0");

            // Unlink cleanly at end
            rig.CheckResult(rig.CallMethod(0x0061f640, Arg(p0)), "none", "final unlinkfrommissile");
        }
        finally
        {
            def.guidedMissileType = savedGuided;
            g.G_FreeEntity(missile);
            g.G_FreeEntity(nonMissile);
        }
    }
}
