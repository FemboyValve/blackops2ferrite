using T6.Content.Gsc;
using T6.Content.Loader;
using VD = T6.Content.Loader.L.VehicleDef;
using VH = T6.Game.GL.vehicle_t;
using VP = T6.Game.GL.vehicle_physic_t;

namespace T6.Game;

// ============================================================================
// Vehicle damage and death (Docs/T6VehiclePort.md, group 3): G_Damage's vehicle arm G_DamageVehicle (t6mp 004ca930) with
// the "from underneath" test of GScr_Vehicle_DamageScale (006e6c20), the gametype callbacks Scr_VehicleDamage (005d5b20,
// CodeCallback_VehicleDamage) and Scr_VehicleRadiusDamage (00627e40, CodeCallback_VehicleRadiusDamage; G_RadiusDamage's
// vehicle arm 0065c8f4), the methods the callbacks end with, finishvehicledamage (006f69b0) and
// finishvehicleradiusdamage (005dfd30), isvehicleimmunetodamage (00601c50) over VEH_IsImmune (00458f80), and the
// pain / die handlers of entityHandlers[0x19 / 0x1a]: Scr_Vehicle_Pain (00485e50) and Scr_Vehicle_Die (0053b190).
// Transcribed from the t6mp bodies; the dedicated server's g_combat_mp.cpp / g_vehicle_part01.cpp name them.
//
// t6mp differences from the dedicated server's source: GScr_Vehicle_DamageScale takes the attacker and inflictor too
// and G_DamageVehicle discards its float result (only the "underneath" flag reaches the script);
// Scr_VehicleRadiusDamage takes the damage flags (5) and the time offset (0) as arguments; Scr_Vehicle_Pain launches a
// Nitrous vehicle without the server's "mod > 2" test (Launch_Vehicle filters the means of death itself).
// ============================================================================

internal sealed partial class T6ServerGame
{
    internal const uint VehiclePainAddress = 0x00485e50, VehicleDieAddress = 0x0053b190;

    void RegisterVehicleDamageMethods()
    {
        Method(0x006f69b0, (g, e) => g.CMD_VEH_FinishVehicleDamage(e));                         // finishvehicledamage
        Method(0x005dfd30, (g, e) => g.CMD_VEH_FinishVehicleRadiusDamage(e));                   // finishvehicleradiusdamage
        Method(0x00601c50, (g, e) => g.CMD_VEH_IsVehicleImmuneToDamage(e));                     // isvehicleimmunetodamage
    }

    // ===== t6mp 004ca930: G_DamageVehicle(targ, inflictor, attacker, dir, point, damage, dflags, mod, weapon, hitLoc, timeOffset, modelIndex, partName) =====
    // Only a vehicle that takes damage, for a positive damage, with health left. An unset weapon (0xff) is the
    // inflictor's, else the attacker's, else none. The damage itself is the script's: CodeCallback_VehicleDamage.
    internal void G_DamageVehicle(uint targ, uint inflictor, uint attacker, float[]? dir, float[]? point, int damage, int dflags, int mod,
        uint weapon, int hitLoc, int timeOffset, uint modelIndex, uint partName)
    {
        if (mem.U8(targ + GE.takedamage) == 0 || damage <= 0 || mem.I32(targ + GE.health) <= 0)
            return;                                                                             // 004ca935..004ca95b
        if ((weapon & 0xff) == 0xff)
            weapon = inflictor != 0 ? G_GetWeaponForEntity(inflictor) : attacker != 0 ? G_GetWeaponForEntity(attacker) : 0;   // 004ca971..004ca995 00609c90
        int damageFromUnderneath = GScr_Vehicle_DamageFromUnderneath(targ, point, mod);         // 004ca9b0 006e6c20 (fstp st(0): the scale is dropped)
        Scr_VehicleDamage(targ, inflictor, attacker, damage, dflags, mod, weapon, point, dir, hitLoc, timeOffset, damageFromUnderneath,
            modelIndex, partName);                                                              // 004ca9ed 005d5b20
    }

    // ===== t6mp 006e6c20: GScr_Vehicle_DamageScale(targ, attacker, inflictor, point, mod, weapon, &damageFromUnderneath) =====
    // Its float result (the directional damage scale from the vehDamage dvars) is discarded by its only caller
    // (004ca9b5), and it has no other side effect than the flag: what is ported is the flag. A Nitrous vehicle whose def
    // has noDirectionalDamage, MOD_BURNED and every means of death other than MOD_GRENADE_SPLASH leave it 0. A grenade
    // splash sets it when the point is no more than 10 units above the top of half the vehicle's height
    // (r.maxs[2] * 0.5 + origin z) and within 0.8 * r.maxs[1] of the vehicle's origin.
    int GScr_Vehicle_DamageFromUnderneath(uint targ, float[]? point, int mod)
    {
        uint veh = VehicleOf(targ);
        uint nitrous = mem.U32(veh + VH.nitrousVehicle);
        if (nitrous != 0 && Database.Memory.I32(mem.U32(nitrous + 0x25c) + VD.noDirectionalDamage) != 0)
            return 0;                                                                           // 006e6c3c..006e6c67
        if (mod == Mod.Burned)
            return 0;                                                                           // 006e6c6d
        if (mod != Mod.GrenadeSplash && mod != Mod.ProjectileSplash)
            return 0;                                                                           // 006e6c7b..006e6c8b, 006e6dd1: the non-explosive arms only compute the scale
        if (point == null)
            throw Trap(0x006e6e4a, "GScr_Vehicle_DamageScale: splash damage to a vehicle without a point (retail reads a NULL pointer)");
        if (mod != Mod.GrenadeSplash)
            return 0;                                                                           // 006e6e80: MOD_PROJECTILE_SPLASH only computes the scale
        uint origin = veh + VH.phys + VP.origin;
        float dx = mem.F32(origin) - point[0], dy = mem.F32(origin + 4) - point[1], dz = mem.F32(origin + 8) - point[2];   // 006e6e3a..006e6e7c
        float reach = mem.F32(targ + GE.r_maxs + 4) * 0.8f;                                     // 006e6e6c: [targ + 0x110] * c61854
        float top = mem.F32(targ + GE.r_maxs + 8) * 0.5f + mem.F32(origin + 8);                 // 006e6e85..006e6e9d
        if (top > point[2] - 10.0f && reach * reach > dy * dy + dx * dx + dz * dz)              // 006e6ea5..006e6ec5
            return 1;                                                                           // 006e6ecb
        return 0;
    }

    // ===== t6mp 005d5b20: Scr_VehicleDamage(self, inflictor, attacker, damage, dflags, mod, weapon, point, dir, hitLoc, timeOffset, damageFromUnderneath, modelIndex, partName) =====
    // Thirteen arguments for CodeCallback_VehicleDamage(inflictor, attacker, damage, flags, mod, weapon, point, dir,
    // hitLoc, timeOffset, damageFromUnderneath, modelIndex, partName), in reverse. No part name is "unknown_location".
    void Scr_VehicleDamage(uint self, uint inflictor, uint attacker, int damage, int dflags, int mod, uint weapon, float[]? point,
        float[]? dir, int hitLoc, int timeOffset, int damageFromUnderneath, uint modelIndex, uint partName)
    {
        if (partName == 0)
            partName = scr_const["unknown_location"];                                           // 005d5b2e: scr_const 024e55b4
        GscVm.Scr_AddConstString(inst, partName);                                               // 005d5b38 0066b740
        GscVm.Scr_AddInt(inst, (int)modelIndex);                                                // 005d5b4a 00523b50
        GscVm.Scr_AddInt(inst, damageFromUnderneath);                                           // 005d5b59
        GscVm.Scr_AddInt(inst, timeOffset);                                                     // 005d5b68
        GscVm.Scr_AddConstString(inst, hitLocConstNames_[hitLoc]);                              // 005d5b75 0057aa50, 005d5b80
        AddVectorOrUndefined(dir);                                                              // 005d5b96 / 005d5ba2
        AddVectorOrUndefined(point);                                                            // 005d5bb8 / 005d5bc4
        AddString(T6BgWeaponsAttach.GetWeaponName(WeaponDefs, weapon));                         // 005d5bde 00458190, 005d5be6
        AddMeansOfDeath(mod);                                                                   // 005d5bf5..005d5c15
        GscVm.Scr_AddInt(inst, dflags);                                                         // 005d5c27
        GscVm.Scr_AddInt(inst, damage);                                                         // 005d5c36
        AddEntityOrUndefined(attacker);                                                         // 005d5c4c / 005d5c58
        AddEntityOrUndefined(inflictor);                                                        // 005d5c6e / 005d5c7a
        Scripts.ExecEntThreadAndFree(this, mem.I32(self + GE.s_number), g_scr_data.gametype_vehicledamage, 0xd);   // 005d5c92 00453080, 005d5c9d 005dd4c0
    }

    // ===== t6mp 00627e40: Scr_VehicleRadiusDamage(self, inflictor, attacker, damage, innerDamage, outerDamage, dflags, mod, weapon, point, radius, coneAngleCos, coneDirection, timeOffset) =====
    // Thirteen arguments for CodeCallback_VehicleRadiusDamage(inflictor, attacker, damage, innerDamage, outerDamage,
    // flags, mod, weapon, point, radius, coneAngleCos, coneDirection, timeOffset), in reverse. An unset weapon is none.
    internal void Scr_VehicleRadiusDamage(uint self, uint inflictor, uint attacker, int damage, float innerDamage, float outerDamage, int dflags,
        int mod, uint weapon, float[]? point, float radius, float coneAngleCos, float[]? coneDirection, int timeOffset)
    {
        if ((weapon & 0xff) == 0xff)
            weapon = 0;                                                                         // 00627e46
        GscVm.Scr_AddInt(inst, timeOffset);                                                     // 00627e65 00523b50
        AddVectorOrUndefined(coneDirection);                                                    // 00627e7b / 00627e87
        GscVm.Scr_AddFloat(inst, coneAngleCos);                                                 // 00627ea0 006025a0
        GscVm.Scr_AddFloat(inst, radius);                                                       // 00627eb8
        AddVectorOrUndefined(point);                                                            // 00627ece / 00627eda
        AddString(T6BgWeaponsAttach.GetWeaponName(WeaponDefs, weapon));                         // 00627ef4 00458190, 00627efc
        AddMeansOfDeath(mod);                                                                   // 00627f0b..00627f2b
        GscVm.Scr_AddInt(inst, dflags);                                                         // 00627f3d
        GscVm.Scr_AddFloat(inst, outerDamage);                                                  // 00627f55
        GscVm.Scr_AddFloat(inst, innerDamage);                                                  // 00627f6d
        GscVm.Scr_AddInt(inst, damage);                                                         // 00627f7c
        AddEntityOrUndefined(attacker);                                                         // 00627f92 / 00627f9e
        AddEntityOrUndefined(inflictor);                                                        // 00627fb4 / 00627fc0
        Scripts.ExecEntThreadAndFree(this, mem.I32(self + GE.s_number), g_scr_data.gametype_vehicleradiusdamage, 0xd);   // 00627fd9 00453080, 00627fe4
    }

    // ===== t6mp 006f69b0: finishvehicledamage(inflictor, attacker, damage, dflags, mod, weapon, point, dir, hitLoc, psOffsetTime, damageFromUnderneath, modelIndex, partName, ejectOccupants) =====
    // The method CodeCallback_VehicleDamage ends with: the (already scaled) damage goes through the destructible (unless
    // dflags 1), the health drops, a killing hit with the eject flag unlinks every occupant but the attacker, the
    // "damage" notify is sent, and the vehicle's die handler (after a "death" notify of six values, health clamped to
    // -999) or pain handler runs. The pain handler gets the damage as the script passed it, the die handler what the
    // destructible left.
    void CMD_VEH_FinishVehicleDamage(scr_entref_t entref)
    {
        uint self = ScriptVehicleOfEntref(entref);                                              // 006f69b0..006f69df 00868f80
        uint inflictor = WorldEntity, attacker = WorldEntity;                                   // 006f69e5: g_entities[0x3fe] (022b6188)
        float[]? point = null, dir = null;
        int damage = GscVm.Scr_GetInt(inst, 2);                                                 // 006f69f7 004e5920
        if (damage <= 0)
            return;                                                                             // 006f6a03
        if (GscVm.Scr_GetType(inst, 0) != 0 && GscVm.Scr_GetPointerType(inst, 0) == VarEntity)
            inflictor = SpawnScrGetEntity(0);                                                   // 006f6a0b..006f6a2f 00443170
        if (GscVm.Scr_GetType(inst, 1) != 0 && GscVm.Scr_GetPointerType(inst, 1) == VarEntity)
            attacker = SpawnScrGetEntity(1);                                                    // 006f6a36..006f6a5c
        int dflags = GscVm.Scr_GetInt(inst, 3);                                                 // 006f6a61
        int mod = G_MeansOfDeathFromScriptParam(4);                                             // 006f6a6c 0059dd70
        string weaponName = S(GscVm.Scr_GetString(inst, 5));                                    // 006f6a77 0054e990
        uint weapon = G_GetWeaponForFullName(weaponName);                                       // 006f6a81 006f80f0
        if (GscVm.Scr_GetType(inst, 6) != 0)
        {
            point = new float[3];
            GscVm.Scr_GetVector(inst, 6, point);                                                // 006f6aa3 006be970
        }
        if (GscVm.Scr_GetType(inst, 7) != 0)
        {
            dir = new float[3];
            GscVm.Scr_GetVector(inst, 7, dir);                                                  // 006f6acc
        }
        int hitLoc = HitLocFromConst((ushort)GscVm.Scr_GetConstString(inst, 8));                // 006f6ae0 004c8ba0, 006f6ae6 005f7710
        int psOffsetTime = GscVm.Scr_GetInt(inst, 9);                                           // 006f6af3
        int damageFromUnderneath = GscVm.Scr_GetInt(inst, 10);                                  // 006f6b00
        uint modelIndex = (uint)GscVm.Scr_GetInt(inst, 11);                                     // 006f6b0d
        uint partName = GscVm.Scr_GetConstString(inst, 12);                                     // 006f6b1a
        int ejectOccupants = GscVm.Scr_GetInt(inst, 13);                                        // 006f6b27
        float[] dirNormal = dir != null ? Vec3NormalizeTo(dir) : [0f, 0f, 0f];                  // 006f6b3b..006f6bba
        int scriptDamage = damage;                                                              // 006f6bc0: [esp + 0x40], the pain handler's damage
        if ((dflags & 1) == 0 && mem.U32(self + (uint)GL.gentity_t.destructible) != 0)
        {
            damage = DestructibleDamage(self, attacker,
                dir ?? throw Trap(0x006a98e0, "finishvehicledamage: DestructibleDamage without a direction (retail passes a NULL pointer)"),
                point ?? throw Trap(0x006a98e0, "finishvehicledamage: DestructibleDamage without a point (retail passes a NULL pointer)"),
                damage, mod, modelIndex, partName, weapon);                                     // 006f6be8 006a98e0
        }
        if (mem.I32(self + GE.health) <= 0)
            return;                                                                             // 006f6bf2
        // 006f6bff..006f6c05: g_debugDamage is read (00478710) and its value dropped (the debug print is compiled out).
        mem.I32(self + GE.health) -= damage;                                                    // 006f6c0a
        if (ejectOccupants != 0 && mem.I32(self + GE.health) <= 0)
        {
            for (int seat = 0; seat < VehicleSeatCount; ++seat)                                 // 006f6c30..006f6c68
            {
                uint occupant = VEH_GetSeatOccupantEntity(VehicleOf(self), seat);               // 006f6c3c 004156a0
                if (occupant != attacker && occupant != 0)
                    VEH_UnlinkPlayer(occupant, false, "Ejecting teammates");                    // 006f6c54 00563d20
            }
        }
        G_DamageNotify(scr_const["damage"], self, attacker, dir, point, damage, mod, dflags, modelIndex, partName, weaponName, 0);   // 006f6c96 00463390
        int health = mem.I32(self + GE.health);
        byte handler = mem.U8(self + GE.handler);
        if (health > 0)
        {
            uint pain = EntityPain(handler);                                                    // 006f6d5b..006f6d68: entityHandlers[handler].pain
            if (pain != 0)
                CallPainHandler(pain, self, attacker, scriptDamage, point, mod, dirNormal, hitLoc, weapon);   // 006f6d8e
            return;
        }
        if (health < -999)
            mem.I32(self + GE.health) = -999;                                                   // 006f6cb3
        GscVm.Scr_AddConstString(inst, ModConst(mod));                                          // 006f6cbd..006f6cca: modNames[mod] (G_MeansOfDeathFromScriptParam's range)
        GscVm.Scr_AddVector(inst, dir ?? throw Trap(0x006f6cd6, "finishvehicledamage: a killing hit without a direction (retail adds a NULL vector)"));
        GscVm.Scr_AddVector(inst, point ?? throw Trap(0x006f6ce2, "finishvehicledamage: a killing hit without a point (retail adds a NULL vector)"));
        AddString(weaponName);                                                                  // 006f6cee 0048f350
        GscVm.Scr_AddInt(inst, damageFromUnderneath);                                           // 006f6cfa
        Scr_AddEntity(attacker);                                                                // 006f6d02 006a4790
        GscVm.Scr_NotifyNum(inst, mem.I32(self + GE.s_number), 0, scr_const["death"], 6);       // 006f6d12 00415b40
        uint die = EntityDie(handler);                                                          // 006f6d17..006f6d24: entityHandlers[handler].die
        if (die != 0)
            CallDieHandler(die, self, inflictor, attacker, damage, mod, weapon, dirNormal, hitLoc, psOffsetTime);   // 006f6d4e
    }

    // ===== t6mp 005dfd30: finishvehicleradiusdamage(inflictor, attacker, damage, innerDamage, outerDamage, dflags, mod, weapon, point, radius, coneAngleCos, coneDirection, psOffsetTime) =====
    // The method CodeCallback_VehicleRadiusDamage ends with: the damage is scaled by how much of the vehicle the point
    // reaches (CanDamage, contents 0x802013; nothing when it reaches none), a destructible vehicle takes the radius
    // damage on its pieces and what they pass on replaces the damage, and the rest is ordinary damage (G_Damage, which
    // comes back through CodeCallback_VehicleDamage) along the direction from the point to the vehicle's origin.
    void CMD_VEH_FinishVehicleRadiusDamage(scr_entref_t entref)
    {
        uint self = ScriptVehicleOfEntref(entref);                                              // 005dfd30..005dfd5e 00868f80
        uint inflictor = WorldEntity, attacker = WorldEntity;                                   // 005dfd60
        int damage = GscVm.Scr_GetInt(inst, 2);                                                 // 005dfd79 004e5920
        if (damage <= 0)
            return;                                                                             // 005dfd85
        if (GscVm.Scr_GetType(inst, 0) != 0 && GscVm.Scr_GetPointerType(inst, 0) == VarEntity)
            inflictor = SpawnScrGetEntity(0);                                                   // 005dfd8f..005dfdb6
        if (GscVm.Scr_GetType(inst, 1) != 0 && GscVm.Scr_GetPointerType(inst, 1) == VarEntity)
            attacker = SpawnScrGetEntity(1);                                                    // 005dfdbe..005dfde5
        float innerDamage = (float)GscVm.Scr_GetFloat(inst, 3);                                 // 005dfdee 00581e50
        float outerDamage = (float)GscVm.Scr_GetFloat(inst, 4);                                 // 005dfdfb
        int dflags = GscVm.Scr_GetInt(inst, 5);                                                 // 005dfe08
        int mod = G_MeansOfDeathFromScriptParam(6);                                             // 005dfe13 0059dd70
        uint weapon = G_GetWeaponForFullName(S(GscVm.Scr_GetString(inst, 7)));                  // 005dfe1e 0054e990, 005dfe24 006f80f0
        float[]? point = null, coneDirection = null;
        if (GscVm.Scr_GetType(inst, 8) != 0)
        {
            point = new float[3];
            GscVm.Scr_GetVector(inst, 8, point);                                                // 005dfe44 006be970
        }
        float radius = (float)GscVm.Scr_GetFloat(inst, 9);                                      // 005dfe50
        float coneAngleCos = (float)GscVm.Scr_GetFloat(inst, 10);                               // 005dfe5d
        if (GscVm.Scr_GetType(inst, 11) != 0)
        {
            float[] cone = new float[3];
            GscVm.Scr_GetVector(inst, 11, cone);                                                // 005dfe83
            coneDirection = Vec3NormalizeTo(cone);                                              // 005dfe88..005dff02 (in place)
        }
        GscVm.Scr_GetInt(inst, 12);                                                             // 005dff0a: psOffsetTime is read and dropped
        if (point == null)
            throw Trap(0x005dff33, "finishvehicleradiusdamage: no point (retail uses an uninitialised vector)");
        float damageScale = CanDamage(self, inflictor, point, coneAngleCos, coneDirection, 0x802013);   // 005dff33 00505330
        if (!(damageScale > 0.0f))
            return;                                                                             // 005dff3c..005dff47
        float[] dir =
        [
            mem.F32(self + GE.r_currentOrigin) - point[0],                                      // 005dff4d..005dff83
            mem.F32(self + GE.r_currentOrigin + 4) - point[1],
            mem.F32(self + GE.r_currentOrigin + 8) - point[2],
        ];
        if (mem.U32(self + (uint)GL.gentity_t.destructible) != 0)
            damage = (int)DestructibleRadiusDamage(self, point, innerDamage, outerDamage, radius, mod, attacker, weapon);   // 005dffc5 006cd2f0, 005dffcd ftol
        G_Damage(self, inflictor, attacker, dir, point, (int)((float)damage * damageScale), dflags, mod, weapon, 0, 0, 0, 0, 0);   // 005dffe5..005e000c 004bb630
    }

    // ===== t6mp 00601c50: isvehicleimmunetodamage(dflags, mod, weapon) =====
    void CMD_VEH_IsVehicleImmuneToDamage(scr_entref_t entref)
    {
        uint self = ScriptVehicleOfEntref(entref);                                              // 00601c50..00601c7b
        int dflags = GscVm.Scr_GetInt(inst, 0);                                                 // 00601c81
        int mod = G_MeansOfDeathFromScriptParam(1);                                             // 00601c8a 0059dd70
        uint weapon = G_GetWeaponForFullName(S(GscVm.Scr_GetString(inst, 2)));                  // 00601c95, 00601c9b 006f80f0
        GscVm.Scr_AddInt(inst, VEH_IsImmune(self, mod, dflags, weapon) ? 1 : 0);                // 00601ca4 00458f80
    }

    // ===== t6mp 00458f80: VEH_IsImmune(ent, mod, dflags, weapon) (server 0061fb50) =====
    // By means of death against the def's damage switches (VehicleDef +8 .. +0x24); dflags 2 is armor piercing.
    internal bool VEH_IsImmune(uint ent, int mod, int dflags, uint weapon)
    {
        XMemory z = Database.Memory;
        uint def = VehDefOf(VehicleOf(ent));                                                    // 00458f93 0044f950
        bool armorPiercing = (dflags & 2) != 0 && z.I32(def + VD.armorPiercingDamage) != 0;
        switch (mod)                                                                            // 00458fa1: the byte table 00459060 into the jump table 00459040
        {
            case Mod.Unknown:
            case Mod.Explosive:
            case Mod.Gas:
                return false;                                                                   // 00458fcb
            case Mod.PistolBullet:
            case Mod.RifleBullet:
                return z.I32(def + VD.bulletDamage) == 0 && !armorPiercing;                     // 00458fb8
            case Mod.Grenade:
            case Mod.GrenadeSplash:
                if ((int)WeaponDefs.Def(weapon).projExplosion == 6)                             // 00458fd4 005846f0, [def + 0x6ec]
                    return z.I32(def + VD.heavyExplosiveDamage) == 0;                           // 00458fe5
                return !armorPiercing && z.I32(def + VD.grenadeDamage) == 0;                    // 00458fef
            case Mod.Projectile:
            case Mod.Impact:
                return !armorPiercing && z.I32(def + VD.projectileDamage) == 0;                 // 00459006
            case Mod.ProjectileSplash:
                return z.I32(def + VD.projectileSplashDamage) == 0;                             // 0045901d
            case Mod.Crush:
                return z.I16(def + VD.cameraMode) != 4;                                         // 00459031: word [def + 0x24]
            case Mod.Burned:
                return z.I32(def + VD.remoteControl) == 0;                                      // 00459027
            default:
                return true;                                                                    // 0045903b
        }
    }

    // ===== t6mp 00485e50: Scr_Vehicle_Pain(self, attacker, damage, point, mod, dir, hitLoc, weapon) (entityHandlers[0x19 / 0x1a].pain; server 006175f0) =====
    // A projectile, grenade or mine weapon jolts the body by the def's joltIntensity; a Nitrous vehicle is launched.
    internal void Scr_Vehicle_Pain(uint self, uint attacker, int damage, float[]? point, int mod, float[]? dir, int hitLoc, uint weapon)
    {
        T6WeaponDef weapDef = WeaponDefs.Def(weapon);                                           // 00485e57 005846f0
        uint veh = VehicleOf(self);
        uint def = VehDefOf(veh);                                                               // 00485e70 0044f950
        if (weapDef.weapType is T6WeapType.WEAPTYPE_PROJECTILE or T6WeapType.WEAPTYPE_GRENADE or T6WeapType.WEAPTYPE_MINE)
        {
            VEH_JoltBody(self, dir ?? throw Trap(0x00674b20, "Scr_Vehicle_Pain: a jolt without a direction (retail reads a NULL pointer)"),
                Database.Memory.F32(def + VD.joltIntensity), 0.0f, 0.0f);                       // 00485eaf 00674b20
        }
        if (mem.U32(veh + VH.nitrousVehicle) != 0)
        {
            if (point == null || dir == null)
                throw Trap(0x00661700, "Scr_Vehicle_Pain: Launch_Vehicle without a point / direction (retail reads a NULL pointer)");
            Launch_Vehicle(self, damage, new System.Numerics.Vector3(point[0], point[1], point[2]), dir, mod);   // 00485ed7 00661700
        }
    }

    // ===== t6mp 0053b190: Scr_Vehicle_Die(self, inflictor, attacker, damage, mod, weapon, dir, hitLoc, psTimeOffset) (entityHandlers[0x19 / 0x1a].die; server 00617a90) =====
    // An aircraft (def type 6 / 3) only clips against solids from now on. Unless the vehicle keeps its riders (vehicle
    // flags 0x100) or is remote controlled (eFlags2 0x10000000): the owner (r.ownerNum) and then every seat occupant
    // gets "vehicle_death" (1), is unlinked, and dies with at least 100000 damage if it was alive. A projectile /
    // grenade / mine kill jolts the body. The attacking client is told "destroyed_vehicle" (the last rider, the weapon
    // name: "tankGun" from a vehicle seat, "none" without a weapon). The entity's vehicle anim state bits (s.un2 & 0x1e0)
    // are cleared and it is flagged dead (flags 0x40000).
    internal void Scr_Vehicle_Die(uint self, uint inflictor, uint attacker, int damage, int mod, uint weapon, float[]? dir, int hitLoc, int psTimeOffset)
    {
        uint veh = VehicleOf(self);
        uint def = VehDefOf(veh);                                                               // 0053b1b5 0044f950
        uint lastRider = 0;                                                                     // [esp + 0x10]
        if (G_IsVehicleAircraft(def))
            mem.I32(self + (uint)GL.gentity_t.clipmask) = 1;                                    // 0053b1c1 00636cb0, 0053b1cd
        if ((mem.U32(veh + VH.flags) & 0x100) == 0 && (mem.U32(self + GE.s_lerp + GL.LerpEntityState.eFlags2) >> 0x1c & 1) == 0)   // 0053b1dd..0053b1f5
        {
            ushort ownerNum = mem.U16(self + GE.r_ownerNum);                                    // 0053b1fb
            if (ownerNum != 0)
            {
                uint owner = T6GameMemory.Ent(ownerNum - 1);                                    // 0053b220: g_entities - 0x31c + n * 0x31c
                GscVm.Scr_AddInt(inst, 1);                                                      // 0053b234
                GscVm.Scr_NotifyNum(inst, mem.I32(owner + GE.s_number), 0, scr_const["vehicle_death"], 1);   // 0053b25e 00415b40
                VEH_UnlinkPlayer(owner, false, "Scr_Vehicle_Die A");                            // 0053b285 00563d20
                lastRider = owner;                                                              // 0053b230
                if (mem.I32(owner + GE.health) > 0)
                    player_die(owner, inflictor, attacker, damage > 100000 ? damage : 100000, mod, weapon, dir, 0, psTimeOffset);   // 0053b296..0053b2ca 00522850
            }
            for (uint seat = 0; seat < VehicleSeatCount; ++seat)                                // 0053b2d9..0053b3a2: vehicle_t +0x724 .. +0x750
            {
                int occupant = mem.I32(veh + VH.seats + seat * 4);
                if (occupant is VehicleSeatFree or VehicleSeatScript)
                    continue;                                                                   // 0053b2f2..0053b304
                uint rider = T6GameMemory.Ent(occupant);
                GscVm.Scr_AddInt(inst, 1);                                                      // 0053b31c
                GscVm.Scr_NotifyNum(inst, mem.I32(rider + GE.s_number), 0, scr_const["vehicle_death"], 1);   // 0053b32c
                VEH_UnlinkPlayer(rider, false, "Scr_Vehicle_Die B");                            // 0053b339
                lastRider = rider;                                                              // 0053b348
                if (mem.I32(rider + GE.health) > 0)
                    player_die(rider, inflictor, attacker, damage > 100000 ? damage : 100000, mod, weapon, dir, 0, psTimeOffset);   // 0053b36f 004d6310 I_max, 0053b382
            }
        }
        bool hasWeapon = weapon != 0 && (weapon & 0xff) != 0 && (weapon & 0xff) != 0xff;        // 0053b3bb..0053b3d4
        if (attacker != 0 && hasWeapon &&
            WeaponDefs.Def(weapon).weapType is T6WeapType.WEAPTYPE_PROJECTILE or T6WeapType.WEAPTYPE_GRENADE or T6WeapType.WEAPTYPE_MINE)   // 0053b3d7 005846f0
        {
            VEH_JoltBody(self, dir ?? throw Trap(0x00674b20, "Scr_Vehicle_Die: a jolt without a direction (retail reads a NULL pointer)"),
                Database.Memory.F32(def + VD.joltIntensity), 0.0f, 0.0f);                       // 0053b419 00674b20
        }
        if (lastRider != 0 && attacker != 0 && mem.U32(attacker + GE.client) is var attackerClient && attackerClient != 0)   // 0053b421..0053b438
        {
            Scr_AddEntity(lastRider);                                                           // 0053b43d 006a4790
            if ((mem.U32(attackerClient + GL.playerState_s.eFlags) & 0x4000) != 0)
                AddString("tankGun");                                                           // 0053b457
            else
                AddString(hasWeapon ? T6BgWeaponsAttach.GetWeaponName(WeaponDefs, weapon) : "none");   // 0053b484 00458190 / 0053b496
            GscVm.Scr_NotifyNum(inst, mem.I32(attacker + GE.s_number), 0, scr_const["destroyed_vehicle"], 2);   // 0053b4b0
        }
        mem.U16(self + (uint)(GL.gentity_t.s + GL.entityState_s.un2)) &= 0xfe1f;                // 0053b4bd: word [self + 0x90]
        mem.U32(self + GE.flags) |= 0x40000;                                                    // 0053b4c4
    }
}
