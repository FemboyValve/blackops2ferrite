using System.Numerics;
using T6.Content.Gsc;
using T6.Content.Loader;
using VD = T6.Content.Loader.L.VehicleDef;
using VH = T6.Game.GL.vehicle_t;
using VP = T6.Game.GL.vehicle_physic_t;
using VT = T6.Game.GL.VehicleTags;
using VTU = T6.Game.GL.VehicleTurret;

namespace T6.Game;

// ============================================================================
// The vehicle script methods of the turret, the gunners and the weapons (Docs/T6VehiclePort.md, group 4), registered
// under their t6mp handler addresses (scriptvehicle_methods 00c771e0; the helicopter table 00c74b18 shares the handlers)
// and transcribed from the t6mp bodies (the dedicated server's Vehicle\g_vehicle_script_cmd.cpp names them CMD_VEH_*).
// Every method takes its vehicle through VEH_GetVehicle (00868f80: "not an entity", "entity %i is not a
// script_vehicle"), here ScriptVehicleOfEntref.
// ============================================================================

internal sealed partial class T6ServerGame
{
    /// <summary>vehicle_t.flags 0x20: the turret takes no script target (the target setters return at once, e.g. t6mp 00536414).</summary>
    const int VEH_FLAG_NO_TURRET_TARGET = 0x20;

    /// <summary>vehicle_t.flags 0x80: the vehicle's flame weapon fires (set by fireweapon, cleared by stopfireweapon).</summary>
    const int VEH_FLAG_FLAME_FIRING = 0x80;

    void RegisterVehicleWeaponMethods()
    {
        Method(0x005363e0, (g, e) => g.CMD_VEH_SetTurretTargetVec(e));
        Method(0x00685ca0, (g, e) => g.CMD_VEH_SetTurretTargetEnt(e));
        Method(0x0045fff0, (g, e) => g.CMD_VEH_ClearTurretTarget(e));
        Method(0x006749d0, (g, e) => g.CMD_VEH_SetGunnerTargetVec(e));
        // 00521ec0 getgunnertargetvec(gunner): the gunner's target vector.
        Method(0x00521ec0, (g, e) =>
        {
            uint veh = g.VehicleOf(g.ScriptVehicleOfEntref(e));
            int gunner = g.VehGunnerParam(GscVm.Scr_GetInt(g.inst, 0), "GetGunnerTargetVec");
            Span<float> v = stackalloc float[3];
            for (uint i = 0; i < 3; ++i)
                v[(int)i] = g.mem.F32(VehGunnerTarget(veh, gunner) + VGT_targetOrigin + i * 4);
            GscVm.Scr_AddVector(g.inst, v);                                                     // 00521f25 0052c450
        });
        Method(0x00469430, (g, e) => g.CMD_VEH_SetGunnerTargetEnt(e));
        // 006eca80 cleargunnertarget([gunner]): the gunner (0 without a parameter) has no script target any more.
        Method(0x006eca80, (g, e) =>
        {
            uint veh = g.VehicleOf(g.ScriptVehicleOfEntref(e));
            int gunner = GscVm.Scr_GetNumParam(g.inst) != 0 ? g.VehGunnerParam(GscVm.Scr_GetInt(g.inst, 0), "ClearGunnerTarget") : 0;
            uint target = VehGunnerTarget(veh, gunner);
            g.mem.I32(target + VGT_valid) = 0;
            g.mem.I32(target + VGT_targetEnt) = 0x3ff;
            g.VehWriteVec(target + VGT_targetOffset, Vector3.Zero);
            g.VehWriteVec(target + VGT_targetOrigin, Vector3.Zero);
        });
        // 004f5390 setgunnerturretontargetrange(gunner [, range]): the range (0 without the parameter) inside which
        // "gunner_turret_on_target" is notified. The index is validated after both parameters are read.
        Method(0x004f5390, (g, e) =>
        {
            uint veh = g.VehicleOf(g.ScriptVehicleOfEntref(e));
            int gunner = GscVm.Scr_GetInt(g.inst, 0);
            float range = GscVm.Scr_GetNumParam(g.inst) > 1 ? (float)GscVm.Scr_GetFloat(g.inst, 1) : 0.0f;   // 004f53e8 00581e50
            gunner = g.VehGunnerParam(gunner, "SetGunnerTurretOnTargetRange");
            g.mem.F32(VehGunnerTurret(veh, gunner) + VTU.turretOnTargetRange) = range;
        });
        // 004081b0 getgunnertargetent(gunner): the gunner's target entity while it is in use, else undefined.
        Method(0x004081b0, (g, e) =>
        {
            uint veh = g.VehicleOf(g.ScriptVehicleOfEntref(e));
            int gunner = g.VehGunnerParam(GscVm.Scr_GetInt(g.inst, 0), "GetGunnerTargetEnt");
            int targetNum = g.mem.I32(VehGunnerTarget(veh, gunner) + VGT_targetEnt);
            if (targetNum != 0x3ff && g.mem.U8(T6GameMemory.Ent(targetNum) + GE.r_inuse) != 0)
                g.Scr_AddEntity(T6GameMemory.Ent(targetNum));                                   // 00408232 006a4790
            else
                GscVm.Scr_AddUndefined(g.inst);                                                 // 0040823f 004099d0
        });
        // 006dff70 getgunneranimpitch(gunner) / 00570650 getgunneranimyaw(gunner): the gunner's pitch / yaw (the entity
        // state short) relative to its rest angle, wrapped to [-180, 180).
        Method(0x006dff70, (g, e) => g.CMD_VEH_GetGunnerAnimAngle(e, 0, "GetGunnerAnimPitch"));
        Method(0x00570650, (g, e) => g.CMD_VEH_GetGunnerAnimAngle(e, 1, "GetGunnerAnimYaw"));
        // 006f1fe0 setvehweapon(name): s.weapon = BG_FindWeaponForName (005d8250: a registered weapon, else 0), weaponModel 0.
        Method(0x006f1fe0, (g, e) =>
        {
            uint ent = g.ScriptVehicleOfEntref(e);
            g.mem.U32(ent + GL.gentity_t.s + GL.entityState_s.weapon) = (uint)g.WeaponRegistry.FindWeaponForName(B(g.ParamString(0)));
            g.mem.U8(ent + GL.gentity_t.s + GL.entityState_s.weaponModel) = 0;
        });
        Method(0x00531e30, (g, e) => g.CMD_VEH_FireWeapon(e));
        // 00703e20 firegunnerweapon([gunner [, player]]): VEH_FireGunnerWeapon (00515b30); its projectile entity, when
        // it fired one, is returned. The index is validated after both parameters are read.
        Method(0x00703e20, (g, e) =>
        {
            uint ent = g.ScriptVehicleOfEntref(e);
            int gunner = GscVm.Scr_GetNumParam(g.inst) != 0 ? GscVm.Scr_GetInt(g.inst, 0) : 0;
            uint player = GscVm.Scr_GetNumParam(g.inst) > 1 ? g.SpawnScrGetEntity(1) : 0;        // 00703e7b 00443170
            gunner = g.VehGunnerParam(gunner, "FireGunnerWeapon");
            uint projectile = g.VEH_FireGunnerWeapon(ent, gunner, player);                      // 00703ea2
            if (projectile != 0)
                g.Scr_AddEntity(projectile);
        });
        // 0044d6c0 stopfireweapon(): s.lerp.eFlags 0x40 and the flame bit of the vehicle are cleared.
        Method(0x0044d6c0, (g, e) =>
        {
            uint ent = g.ScriptVehicleOfEntref(e);
            g.mem.I32(ent + GE.s_eFlags) &= ~0x40;
            g.mem.I32(g.VehicleOf(ent) + VH.flags) &= ~VEH_FLAG_FLAME_FIRING;
        });
        // 00489960 isturretready(): only for a vehicle a player drives (s.un2 bit 1; else the script error); the turret's
        // fire timer has run out.
        Method(0x00489960, (g, e) =>
        {
            uint ent = g.ScriptVehicleOfEntref(e);
            if ((g.mem.U8(ent + VehUn2) & 1) == 0)
                GscVm.Scr_Error(g.inst, "Must be called on a player controlled vehicle", false);
            GscVm.Scr_AddInt(g.inst, g.mem.I32(g.VehicleOf(ent) + VH.turret + VTU.fireTime) <= 0 ? 1 : 0);
        });
        // 004dc0d0 seatgetweapon(seat): the name of the seat's weapon (0063a0e0; BG_GetWeaponName 00458190), else undefined.
        Method(0x004dc0d0, (g, e) =>
        {
            uint ent = g.ScriptVehicleOfEntref(e);
            uint weapon = g.VEH_GetSeatWeapon(ent, GscVm.Scr_GetInt(g.inst, 0));
            if (weapon == 0 || (weapon & 0xff) == 0)
                GscVm.Scr_AddUndefined(g.inst);
            else
                GscVm.Scr_AddString(g.inst, B(T6BgWeaponsAttach.GetWeaponName(g.WeaponDefs, weapon)));   // 004dc12a 00458190, 004dc132 0048f350
        });
        // 0048faf0 getseatfiringorigin(seat) / 004202d0 getseatfiringangles(seat): VEH_GetSeatFiringOriginAngles (00868ff0).
        Method(0x0048faf0, (g, e) => g.CMD_VEH_GetSeatFiring(e, false));
        Method(0x004202d0, (g, e) => g.CMD_VEH_GetSeatFiring(e, true));
        // 00591a20 isgunnerfiring(gunner): the gunner's fire timer is running (the index is not validated).
        Method(0x00591a20, (g, e) =>
        {
            uint ent = g.ScriptVehicleOfEntref(e);
            int gunner = GscVm.Scr_GetInt(g.inst, 0);
            GscVm.Scr_AddInt(g.inst, g.mem.I32(VehGunnerTurret(g.VehicleOf(ent), gunner) + VTU.fireTime) > 0 ? 1 : 0);
        });
        // 00685720 disablegunnerfiring(gunner, disable): VehicleTurret.flags bit 2 of the gunner (the index is not validated).
        Method(0x00685720, (g, e) =>
        {
            uint ent = g.ScriptVehicleOfEntref(e);
            int gunner = GscVm.Scr_GetInt(g.inst, 0);
            ref int flags = ref g.mem.I32(VehGunnerTurret(g.VehicleOf(ent), gunner) + VTU.flags);
            if (GscVm.Scr_GetInt(g.inst, 1) != 0)
                flags |= 2;
            else
                flags &= ~2;
        });
        // 00637170 getturretheatvalue(seat) / 005b66c0 isvehicleturretoverheating(seat): seat 0 is the turret, seat n the
        // gunner n - 1 (0..4 pass the test; both errors carry getturretheatvalue's text).
        Method(0x00637170, (g, e) =>
        {
            uint turret = g.VehSeatTurretParam(e);
            GscVm.Scr_AddFloat(g.inst, g.mem.F32(turret + VTU.heatVal));                        // 006371dc 006025a0
        });
        Method(0x005b66c0, (g, e) =>
        {
            uint turret = g.VehSeatTurretParam(e);
            GscVm.Scr_AddInt(g.inst, g.mem.I32(turret + VTU.overheating));                      // 005b6725 00523b50
        });
        Method(0x0049bb10, (g, e) => g.CMD_VEH_JoltBody(e));
        // heliturretsighttrace(start, player, hit) / heliturretdogtrace(start, entity, hit) (entity methods).
        Method(0x0084fe00, (g, e) => g.GScr_HeliTurretSightTrace(e, true));
        Method(0x0084fec0, (g, e) => g.GScr_HeliTurretSightTrace(e, false));
    }

    /// <summary>A gunner index parameter: outside 0..3 is the script error "Invalid gunner index set in &lt;Method&gt;" (e.g. t6mp 00674a2c).</summary>
    int VehGunnerParam(int gunner, string method)
    {
        if (gunner >= 4 || gunner < 0)
            GscVm.Scr_Error(inst, $"Invalid gunner index set in {method}", false);
        return gunner;
    }

    /// <summary>The VehicleTurret of a seat parameter (t6mp 006371a0 / 005b66f0): 0 the turret, n the gunner n - 1.</summary>
    uint VehSeatTurretParam(scr_entref_t entref)
    {
        uint veh = VehicleOf(ScriptVehicleOfEntref(entref));
        int seat = GscVm.Scr_GetInt(inst, 0);
        if (seat > 4 || seat < 0)
            GscVm.Scr_Error(inst, "Invalid gunner index set in GetTurretHeatValue", false);
        return seat == 0 ? veh + VH.turret : VehGunnerTurret(veh, seat - 1);
    }

    // ===== t6mp 005363e0: setturrettargetvec(vec) (server CMD_VEH_SetTurretTargetVec 00623f00) =====
    void CMD_VEH_SetTurretTargetVec(scr_entref_t entref)
    {
        uint veh = VehicleOf(ScriptVehicleOfEntref(entref));
        if ((mem.U8(veh + VH.flags) & VEH_FLAG_NO_TURRET_TARGET) != 0)
            return;
        mem.I32(veh + VH.hasTarget) = 1;
        mem.I32(veh + VH.targetEnt) = 0x3ff;
        Span<float> v = stackalloc float[3];
        GscVm.Scr_GetVector(inst, 0, v);                                                        // 0053643a 006be970
        VehWriteVec(veh + VH.targetOrigin, new Vector3(v[0], v[1], v[2]));
        VehWriteVec(veh + VH.targetOffset, Vector3.Zero);
    }

    /// <summary>The height a turret aims above an entity's origin when the script gives no offset (t6mp 00685d48..00685dba):
    /// a sentient's eye (Sentient_GetEye 006180a0), 5 lower for a client; else Entity_GetShootAtPos (005b0280).</summary>
    float VehTargetEyeHeight(uint target, out bool clientTarget)
    {
        clientTarget = false;
        uint sentient = mem.U32(target + (uint)GL.gentity_t.sentient);
        if (sentient != 0)
        {
            clientTarget = mem.U32(target + GE.client) != 0;
            return Sentient_GetEye(sentient)[2] - mem.F32(target + GE.r_currentOrigin + 8);
        }
        return Entity_GetShootAtPos(target)[2] - mem.F32(target + GE.r_currentOrigin + 8);
    }

    // ===== t6mp 00685ca0: setturrettargetent(ent [, offset]) (server CMD_VEH_SetTurretTargetEnt 00623fd0) =====
    // The target entity is flagged 0x80000. Without an offset the turret aims at the entity's eye height (a client: 5 lower).
    void CMD_VEH_SetTurretTargetEnt(scr_entref_t entref)
    {
        uint veh = VehicleOf(ScriptVehicleOfEntref(entref));
        if ((mem.U8(veh + VH.flags) & VEH_FLAG_NO_TURRET_TARGET) != 0)
            return;
        uint target = SpawnScrGetEntity(0);                                                     // 00685ce2 00443170
        mem.I32(veh + VH.hasTarget) = 1;
        mem.I32(veh + VH.targetEnt) = target != 0 ? mem.I32(target + GE.s_number) : 0x3ff;
        if (target != 0)
            mem.I32(target + GE.flags) |= 0x80000;
        if (GscVm.Scr_GetNumParam(inst) > 1)
        {
            Span<float> v = stackalloc float[3];
            GscVm.Scr_GetVector(inst, 1, v);                                                    // 00685d34
            VehWriteVec(veh + VH.targetOffset, new Vector3(v[0], v[1], v[2]));
        }
        else if (target != 0)
        {
            float height = VehTargetEyeHeight(target, out bool clientTarget);
            VehWriteVec(veh + VH.targetOffset, new Vector3(0.0f, 0.0f, clientTarget ? height - 5.0f : height));   // 00685d8d
        }
        else
            VehWriteVec(veh + VH.targetOffset, Vector3.Zero);
        VehWriteVec(veh + VH.targetOrigin, Vector3.Zero);
    }

    // ===== t6mp 0045fff0: clearturrettarget() (server CMD_VEH_ClearTurretTarget 00624140) =====
    // A vehicle a player drives (s.un2 bit 1) keeps hasTarget: its turret follows the driver's view.
    void CMD_VEH_ClearTurretTarget(scr_entref_t entref)
    {
        uint ent = ScriptVehicleOfEntref(entref);
        uint veh = VehicleOf(ent);
        if ((mem.U8(veh + VH.flags) & VEH_FLAG_NO_TURRET_TARGET) != 0)
            return;
        if ((mem.U8(ent + VehUn2) & 1) == 0)
            mem.I32(veh + VH.hasTarget) = 0;
        mem.I32(veh + VH.targetEnt) = 0x3ff;
        VehWriteVec(veh + VH.targetOrigin, Vector3.Zero);
        VehWriteVec(veh + VH.targetOffset, Vector3.Zero);
    }

    // ===== t6mp 006749d0: setgunnertargetvec(vec [, gunner]) (server CMD_VEH_SetGunnerTargetVec 006241f0) =====
    void CMD_VEH_SetGunnerTargetVec(scr_entref_t entref)
    {
        uint veh = VehicleOf(ScriptVehicleOfEntref(entref));
        Span<float> v = stackalloc float[3];
        GscVm.Scr_GetVector(inst, 0, v);
        int gunner = GscVm.Scr_GetNumParam(inst) > 1 ? VehGunnerParam(GscVm.Scr_GetInt(inst, 1), "SetGunnerTargetVec") : 0;
        uint target = VehGunnerTarget(veh, gunner);
        VehWriteVec(target + VGT_targetOrigin, new Vector3(v[0], v[1], v[2]));
        VehWriteVec(target + VGT_targetOffset, Vector3.Zero);
        mem.I32(target + VGT_valid) = 1;
        mem.I32(target + VGT_targetEnt) = 0x3ff;
    }

    // ===== t6mp 00469430: setgunnertargetent(ent [, offset [, gunner]]) (server CMD_VEH_SetGunnerTargetEnt 006243a0) =====
    // Without an offset the gunner aims at the entity's eye height. Retail's "5 lower for a client" is applied to the
    // vehicle's TURRET target offset (vehicle_t +0x534), not to the gunner's (004694da): kept.
    void CMD_VEH_SetGunnerTargetEnt(scr_entref_t entref)
    {
        uint veh = VehicleOf(ScriptVehicleOfEntref(entref));
        uint targetEnt = SpawnScrGetEntity(0);                                                  // 00469467 00443170
        Vector3 offset = Vector3.Zero;
        if (GscVm.Scr_GetNumParam(inst) > 1)
        {
            Span<float> v = stackalloc float[3];
            GscVm.Scr_GetVector(inst, 1, v);                                                    // 00469487
            offset = new Vector3(v[0], v[1], v[2]);
        }
        else if (targetEnt != 0)
        {
            offset = new Vector3(0.0f, 0.0f, VehTargetEyeHeight(targetEnt, out bool clientTarget));
            if (clientTarget)
                mem.F32(veh + VH.targetOffset + 8) = mem.F32(veh + VH.targetOffset + 8) - 5.0f;
        }
        int gunner = GscVm.Scr_GetNumParam(inst) > 2 ? VehGunnerParam(GscVm.Scr_GetInt(inst, 2), "SetGunnerTargetEnt") : 0;
        uint target = VehGunnerTarget(veh, gunner);
        mem.I32(target + VGT_valid) = 1;
        mem.I32(target + VGT_targetEnt) = targetEnt != 0 ? mem.I32(targetEnt + GE.s_number) : 0x3ff;
        VehWriteVec(target + VGT_targetOffset, offset);
        VehWriteVec(target + VGT_targetOrigin, Vector3.Zero);
    }

    // ===== t6mp 006dff70 / 00570650: getgunneranimpitch(gunner) / getgunneranimyaw(gunner) =====
    void CMD_VEH_GetGunnerAnimAngle(scr_entref_t entref, uint axis, string method)
    {
        uint ent = ScriptVehicleOfEntref(entref);
        uint def = VehDefOf(VehicleOf(ent));
        int gunner = VehGunnerParam(GscVm.Scr_GetInt(inst, 0), method);
        float angle = (float)mem.I16(ent + VehGunnerAngles + (uint)gunner * 4 + axis * 2) * VehShortToAngle
            - Database.Memory.F32(def + VD.gunnerRestAngles + (uint)gunner * 8 + axis * 4);
        GscVm.Scr_AddFloat(inst, VehAngleNormalize180Sse(angle));                               // 006e006b 006025a0
    }

    // ===== t6mp 0048faf0 / 004202d0: getseatfiringorigin(seat) / getseatfiringangles(seat) =====
    void CMD_VEH_GetSeatFiring(scr_entref_t entref, bool wantAngles)
    {
        uint ent = ScriptVehicleOfEntref(entref);
        int seat = GscVm.Scr_GetInt(inst, 0);
        Span<float> angles = stackalloc float[3];
        if (!VEH_GetSeatFiringOriginAngles(ent, seat, out Vector3 origin, angles))              // 0048fb34 00868ff0
        {
            GscVm.Scr_Error(inst, $"Can't get firing {(wantAngles ? "angles" : "origin")} for a seat that has no weapon or no flash tag (seat {seat}).", false);
            return;
        }
        if (wantAngles)
            GscVm.Scr_AddVector(inst, angles);
        else
        {
            Span<float> o = [origin.X, origin.Y, origin.Z];
            GscVm.Scr_AddVector(inst, o);
        }
    }

    // ===== t6mp 0049bb10: joltbody(origin, intensity [, speedFrac, decel]) (server CMD_VEH_JoltBody 00622060) =====
    // The body is jolted away from the point (VEH_JoltBody 00674b20 with the normalised direction from the point to the
    // vehicle). With more than two parameters: the speed fraction (within [0, 1]) and the deceleration (mph, not negative).
    void CMD_VEH_JoltBody(scr_entref_t entref)
    {
        uint ent = ScriptVehicleOfEntref(entref);
        uint count = GscVm.Scr_GetNumParam(inst);
        Span<float> point = stackalloc float[3];
        GscVm.Scr_GetVector(inst, 0, point);
        float intensity = (float)GscVm.Scr_GetFloat(inst, 1);
        float speedFrac = 0.0f, decel = 0.0f;
        if (count > 2)
        {
            speedFrac = (float)GscVm.Scr_GetFloat(inst, 2);
            if (0.0f > speedFrac || speedFrac > 1.0f)
                GscVm.Scr_ParamError(inst, 2, "Speed fraction must be between [0,1]");          // 0049bbab 00645aa0
            decel = (float)(GscVm.Scr_GetFloat(inst, 3) * (double)17.6f);                       // 0049bbbc: fmul 00bccbe4
            if (0.0f > decel)
                GscVm.Scr_ParamError(inst, 3, "Deceleration can't be negative");
        }
        Span<float> dir = [mem.F32(ent + GE.r_currentOrigin) - point[0], mem.F32(ent + GE.r_currentOrigin + 4) - point[1],
            mem.F32(ent + GE.r_currentOrigin + 8) - point[2]];
        float length = MathF.Sqrt(dir[1] * dir[1] + dir[0] * dir[0] + dir[2] * dir[2]);
        float inv = 1.0f / (-length >= 0.0f ? 1.0f : length);
        dir[0] = dir[0] * inv;
        dir[1] = dir[1] * inv;
        dir[2] = dir[2] * inv;
        VEH_JoltBody(ent, dir, intensity, speedFrac, decel);                                    // 0049bca5
    }

    // ===== t6mp 00531e30: fireweapon([target [, offset [, eventOnly]]]) (server CMD_VEH_FireWeapon 00625120) =====
    // One pull of the turret weapon (s.weapon; bullet, grenade, projectile, gas or bomb weapons only). A def that jolts
    // is jolted back along its barrel. Every barrel of the pull (BG_GetWeaponFireBarrelInfo) fires from its flash tag
    // (tag_flash, tag_flash2 ...): with eventOnly only the fire event (0x3a + barrel) is added. A projectile weapon of
    // an owned vehicle with a target vector converges on it by at most the weapon's aim padding; a tank fires from its
    // driver's eye at the target vector; a blocked turret (flags 1) fires from barrelOffset behind the flash. The shot
    // is the driver's, else the vehicle's own: a bullet (player or AI spread); a projectile / grenade through the rocket
    // launcher at the parameter target (else the owner's locked target) with the vehicle's velocity, its entity pushed;
    // gas sets the flame bits. Then "weapon_fired" is notified with the pushed projectiles, the fire timer starts and
    // s.lerp.eFlags 0x40 is set.
    void CMD_VEH_FireWeapon(scr_entref_t entref)
    {
        uint ent = ScriptVehicleOfEntref(entref);
        uint veh = VehicleOf(ent);
        uint def = VehDefOf(veh);
        XMemory z = Database.Memory;
        uint weapon = mem.U32(ent + GL.gentity_t.s + GL.entityState_s.weapon);
        string targetname = ScriptStringForFormat(mem.U16(ent + GE.targetname));
        if (weapon == 0 || (weapon & 0xff) == 0)
            GscVm.Scr_Error(inst, $"Invalid weapon specified for [{targetname}]\n", false);    // 00531ea3
        var wp = new T6WeaponParms { Weapon = weapon, Variant = WeaponDefs.Variant(weapon), Def = WeaponDefs.Def(weapon) };   // 00531ec7 006f1130
        int weapType = wp.Def.weapType;
        if (weapType != T6WeapType.WEAPTYPE_BULLET && weapType != T6WeapType.WEAPTYPE_PROJECTILE && weapType != T6WeapType.WEAPTYPE_BOMB
            && weapType != T6WeapType.WEAPTYPE_GAS && weapType != T6WeapType.WEAPTYPE_GRENADE)
            GscVm.Scr_Error(inst, "Vehicles only support bullet, bomb, gas, grenade and projectile weapons\n", false);
        uint count = GscVm.Scr_GetNumParam(inst);
        int eventOnly = count > 2 ? GscVm.Scr_GetInt(inst, 2) : 0;
        uint turret = veh + VH.turret;
        Span<float> m = stackalloc float[12];
        if (z.I32(def + VD.joltVehicle) != 0)
        {
            int barrelBone = mem.I32(veh + VH.boneIndex + VT.barrel);
            if (barrelBone < 0)
                GscVm.Scr_Error(inst, $"No tag_barrel for [{targetname}]\n", false);           // 00531f52
            G_DObjGetWorldBoneIndexMatrix(ent, barrelBone, m);                                  // 00531f7c 0041d1f0
            Span<float> back = [-m[0], -m[1], -m[2]];
            float intensity = z.F32(def + VD.joltIntensity);
            VEH_JoltBody(ent, back, intensity, 0.0f, 0.0f);                                     // 00531ff0 00674b20
            Launch_Vehicle(ent, (int)(intensity * 150.0f), new Vector3(m[9], m[10], m[11]), back, 5);   // 0053201d 00661700
        }
        BG_GetWeaponFireBarrelInfo(wp.Def, mem.I32(turret + VTU.fireBarrel), out int firstBarrel, out int numBarrels);   // 00532041 005cac40
        int fired = 0;
        int lastBarrel = 0;
        Span<float> gunForward = stackalloc float[3];
        Span<float> offset = stackalloc float[3];
        for (int i = 0; i < numBarrels; ++i)
        {
            int barrel = firstBarrel + i;
            lastBarrel = barrel;
            if (eventOnly != 0)
            {
                G_AddEvent(ent, barrel + 0x3a, 0);                                              // 0053207b
                continue;
            }
            int flash = mem.I32(veh + VH.boneIndex + VT.flash + (uint)barrel * 4);
            if (flash < 0)
                GscVm.Scr_Error(inst, $"No {s_vehFlashTags[barrel]} for [{targetname}]\n", false);   // 005320c4
            G_DObjGetWorldBoneIndexMatrix(ent, flash, m);                                       // 005320e8
            var muzzle = new Vector3(m[9], m[10], m[11]);
            if (mem.U16(ent + GE.r_ownerNum) != 0 && numBarrels == 1 && (mem.U8(turret + VTU.flags) & 1) == 0
                && mem.I32(veh + VH.targetEnt) == 0x3ff && weapType != T6WeapType.WEAPTYPE_BULLET)
            {
                // 00532137: converge on the target vector by at most the aim padding on each axis.
                Span<float> dir = [mem.F32(veh + VH.targetOrigin) - m[9], mem.F32(veh + VH.targetOrigin + 4) - m[10], mem.F32(veh + VH.targetOrigin + 8) - m[11]];
                VehVec3Normalize(dir);                                                          // 00532181 004299a0
                Span<float> flashAngles = stackalloc float[3], dirAngles = stackalloc float[3], delta = stackalloc float[3];
                GscVmMath.vectoangles(m[..3], flashAngles);                                     // 00532198 005cd2a0
                GscVmMath.vectoangles(dir, dirAngles);                                          // 005321aa
                float pad = wp.Def.aimPadding;
                delta[0] = VehClamp(VehAngleNormalize180Sse(flashAngles[0] - dirAngles[0]), -pad, pad);   // 005321c4 00403b30, 005321d0..0053221b
                delta[1] = VehClamp(VehAngleNormalize180Sse(flashAngles[1] - dirAngles[1]), -pad, pad);
                delta[2] = 0.0f;
                for (int k = 0; k < 3; ++k)
                    flashAngles[k] = VehAngleNormalize180Sse(flashAngles[k] - delta[k]);        // 0053226e
                GscVmMath.AngleVectors(flashAngles, gunForward, default, default);              // 00532287 0056bdc0
            }
            else
            {
                gunForward[0] = m[0];
                gunForward[1] = m[1];
                gunForward[2] = m[2];
            }
            if (z.I16(def + VD.type) == VEH_TYPE_TANK)
            {
                // 005322eb: a tank with a driver fires along the line from his eye to the target vector.
                uint driver = VEH_GetSeatOccupantEntity(veh, 0);                                // 005322ee 00674090
                uint driverClient = driver == 0 ? 0 : mem.U32(driver + GE.client);
                if (driverClient != 0)
                {
                    muzzle = G_GetPlayerViewOrigin(driverClient);                               // 00532317 00469d00
                    Span<float> viewAngles = stackalloc float[3], f = stackalloc float[3], r = stackalloc float[3], u = stackalloc float[3];
                    VehPlayerViewAngles(driverClient, viewAngles);
                    GscVmMath.AngleVectors(viewAngles, f, r, u);                                // 00532335 0045a390
                    for (int k = 0; k < 3; ++k)
                    {
                        m[k] = f[k];
                        m[3 + k] = r[k];
                        m[6 + k] = u[k];
                    }
                    float dx = mem.F32(veh + VH.targetOrigin) - muzzle.X, dy = mem.F32(veh + VH.targetOrigin + 4) - muzzle.Y,
                        dz = mem.F32(veh + VH.targetOrigin + 8) - muzzle.Z;
                    float length = MathF.Sqrt(dy * dy + dx * dx + dz * dz);
                    float inv = 1.0f / (-length >= 0.0f ? 1.0f : length);
                    gunForward[0] = dx * inv;
                    gunForward[1] = dy * inv;
                    gunForward[2] = dz * inv;
                }
            }
            wp.GunForward = new Vector3(gunForward[0], gunForward[1], gunForward[2]);
            wp.Forward = wp.GunForward;
            wp.Right = new Vector3(m[3], m[4], m[5]);
            wp.Up = new Vector3(m[6], m[7], m[8]);
            if ((mem.U8(turret + VTU.flags) & 1) != 0)
            {
                float behind = -mem.F32(turret + VTU.barrelOffset);                             // 00532476
                wp.MuzzleTrace = new Vector3(gunForward[0] * behind + muzzle.X, gunForward[1] * behind + muzzle.Y, gunForward[2] * behind + muzzle.Z);
            }
            else
                wp.MuzzleTrace = muzzle;
            uint shooter = VEH_GetSeatOccupantEntity(veh, 0);                                   // 005324f4 00674090
            if (shooter == 0)
                shooter = ent;
            float spread = mem.U32(shooter + GE.client) != 0 ? wp.Def.playerSpread : wp.Def.aiSpread;
            switch (weapType)
            {
                case T6WeapType.WEAPTYPE_BULLET:
                    Bullet_Fire(shooter, spread, wp, ent, level_time);                          // 0053254b 00653e00
                    break;
                case T6WeapType.WEAPTYPE_BOMB:
                    throw Trap(0x00434d80, "fireweapon: a bomb weapon (the bomb launcher 00434d80 is not ported)");   // 005325e5
                case T6WeapType.WEAPTYPE_GAS:
                    mem.I32(veh + VH.flags) |= VEH_FLAG_FLAME_FIRING;                           // 005325ff
                    mem.I32(ent + GE.s_eFlags) |= 0x40;
                    if (mem.U32(shooter + GE.client) != 0)
                        mem.U32(mem.U32(shooter + GE.client) + GL.playerState_s.eFlags) |= 0x40;
                    throw Trap(0x006aeec0, "fireweapon: Weapon_Flamethrower_Fire is not ported");   // 0053262c
                default:
                {
                    // 00532639: a projectile (or grenade) weapon through the rocket launcher.
                    uint target = count != 0 ? SpawnScrGetEntity(0) : 0;                        // 00532649 00443170
                    offset.Clear();
                    if (count > 1)
                        GscVm.Scr_GetVector(inst, 1, offset);                                   // 0053266f 006be970
                    Vector3 targetOffset = new Vector3(offset[0], offset[1], offset[2]);
                    uint owner = VehOwnerEntity(ent);
                    uint ownerClient = target == 0 && owner != 0 ? mem.U32(owner + GE.client) : 0;
                    if (ownerClient != 0)
                    {
                        if ((mem.U8(ownerClient + GL.playerState_s.weapLockFlags) & 2) != 0)
                        {
                            target = T6GameMemory.Ent(mem.I32(ownerClient + GL.playerState_s.weapLockedEntnum));   // 005326c0
                            G_TargetGetOffset(target, out targetOffset);                        // 005326d8 0040caa0
                        }
                        else
                            targetOffset = Vector3.Zero;                                        // 005326e2
                    }
                    var gunVel = new Vector3(mem.F32(veh + VH.phys + VP.vel), mem.F32(veh + VH.phys + VP.vel + 4), mem.F32(veh + VH.phys + VP.vel + 8));
                    uint projectile = Weapon_RocketLauncher_Fire(shooter, weapon, wp.Def.fAdsSpread, wp, gunVel, target, targetOffset, false);   // 00532727 00652ce0
                    Scr_AddEntity(projectile);                                                  // 0053272f 006a4790
                    ++fired;
                    break;
                }
            }
            G_AddEvent(ent, barrel + 0x3a, 0);                                                  // 00532746 005ce0f0
        }
        VehNotify(ent, "weapon_fired", fired);                                                  // 00532773 00415b40
        mem.I32(turret + VTU.weaponShotCount)++;                                                // 00532785
        mem.I32(turret + VTU.fireBarrel) = lastBarrel;                                          // 0053278e
        mem.I32(turret + VTU.fireTime) = T6BgWeapons.GetFireTime(WeaponDefs, weapon);           // 00532780 005d24b0
        mem.I32(ent + GE.s_eFlags) |= 0x40;                                                     // 0053279b
    }

    // ===== t6mp 0084fe00 / 0084fec0: heliturretsighttrace(start, player, hit) / heliturretdogtrace(start, entity, hit) =====
    // The point sight trace (SV_SightTracePoint 00441c10, mask 0x3801, passing the helicopter) from the target (a
    // player's origin raised by his view height; any entity's origin raised by 24) to the start point, with the script's
    // hit cache value as the trace's first argument; the cache value after the trace is returned.
    void GScr_HeliTurretSightTrace(scr_entref_t entref, bool player)
    {
        uint self = EntityOfEntref(entref);                                                     // 0084fe0e 0057df30
        Span<float> start = stackalloc float[3], from = stackalloc float[3];
        GscVm.Scr_GetVector(inst, 0, start);
        uint target = SpawnScrGetEntity(1);
        if (player)
        {
            uint client = mem.U32(target + GE.client);
            if (client == 0)
                throw Trap(0x0084fe2a, "heliturretsighttrace: the target is not a client (retail reads its NULL client)");
            for (uint i = 0; i < 3; ++i)
                from[(int)i] = mem.F32(client + GL.playerState_s.origin + i * 4);
            from[2] = mem.F32(client + GL.playerState_s.viewHeightCurrent) + from[2];           // 0084fe57
        }
        else
        {
            for (uint i = 0; i < 3; ++i)
                from[(int)i] = mem.F32(target + GE.r_currentOrigin + i * 4);
            from[2] = from[2] + 24.0f;                                                          // 0084ff0e
        }
        int hit = GscVm.Scr_GetInt(inst, 2);
        var ctx = new SightContext(0x3801, PassEntityNum0: mem.I32(self + GE.s_number), StaticModels: false, Locational: false);   // 0084fe82 005704d0
        SV_SightTracePoint(ref hit, from, start, ctx);                                          // 0084fea1 00441c10
        GscVm.Scr_AddInt(inst, hit);                                                            // 0084fead 00523b50
    }
}
