using System.Numerics;
using T6.Content.Gsc;
using T6.Content.Loader;
using T6.Content.LuiCod;
using VD = T6.Content.Loader.L.VehicleDef;
using VH = T6.Game.GL.vehicle_t;
using VP = T6.Game.GL.vehicle_physic_t;
using VT = T6.Game.GL.VehicleTags;
using VTU = T6.Game.GL.VehicleTurret;

namespace T6.Game;

// ============================================================================
// Vehicle weapons, body and bone controller (Docs/T6VehiclePort.md, group 4): the driver and gunner weapon updates of
// Scr_Vehicle_Think, VEH_FireGunnerWeapon, the body jolt, the rotor arms of a quad rotor and Scr_Vehicle_Controller.
// Transcribed from the t6mp bodies; the dedicated server's CIL_library\source_part132.cpp and Vehicle\g_vehicle_part0x.cpp
// name them.
//
// VehicleTurret (vehicle_t.turret +0x2dc, gunnerTurrets[4] +0x35c; 0x24 bytes): fireTime, fireBarrel, barrelOffset,
// flags (1: the driver's flash is blocked; 2: firing disabled by script), heatVal, turretOnTargetRange, overheating,
// weaponShotCount, turretState.
// ============================================================================

internal sealed partial class T6ServerGame
{
    /// <summary>The fire button of a vehicle's driver (bit 0x22 of a button bit array: word 1, 0x80000000 >> 2) and of the
    /// driver on the def's driver-controlled gun (bit 0x23).</summary>
    const int VehDriverFireButton = 0x22, VehDriverGunButton = 0x23;

    /// <summary>A bit of a button bit array (t6mp e.g. 00863174..00863183: array[bit >> 5] &amp; (0x80000000 >> (bit &amp; 31))).</summary>
    bool VehButton(uint array, int bit) => (mem.U32(array + (uint)(bit >> 5) * 4) & (0x80000000u >> (bit & 0x1f))) != 0;

    /// <summary>client->button_bits (the server header's gclient_t.button_bits; t6mp client + 0x568c).</summary>
    static uint VehClientButtons(uint client) => client + (uint)GC.AfterSess(GL.gclient_t.button_bits);

    Dvar? vehDisableWeaponsDvar_, vehSelfCollisionDvar_, vehDamageForceDvar_;

    // ===== t6mp 00695df0: a client in a vehicle (ps.eFlags 0x4000) while player_disableWeaponsOnVehicle (0324d6a8) is set =====
    bool VehClientWeaponsOnVehicle(uint client) =>
        (mem.U32(client + GL.playerState_s.eFlags) & 0x4000) != 0 && Dvars.Dvar_GetBool(vehDisableWeaponsDvar_ ??= Dvar("player_disableWeaponsOnVehicle"));

    // ===== t6mp 00863670: VEH_UpdateDriverWeapons(ent) (server 0060b5b0) =====
    // A vehicle owned by a client goes on only while that client is in a vehicle with player_disableWeaponsOnVehicle set.
    // The turret weapon's fire timer runs down 50 ms a think: crossing the weapon's reload time from above is event 0x14,
    // reaching 0 is event 0x15; an idle timer clears s.lerp.eFlags 0x40. A vehicle without an owner then clears
    // s.lerp.eFlags2 0x400000 (the minigun spin) and is done.
    //
    // The rest is the driver (the owner client in seat 0, not ps.eFlags 0x10000): the fire button (bit 0x22 of his
    // command) spins a minigun up or down, cools or heats an overheat weapon, and, when the weapon can fire, notifies
    // "turret_fire" with the driver (the script fires). The turret then aims where the driver looks: the target vector is
    // the point 10240 units along his view, cut at what a locational trace (mask 0x280e893) hits; the driver-controlled
    // gun without a script target gets the same point. A tank marks its turret blocked when its barrel cannot see its
    // flash tag.
    void VEH_UpdateDriverWeapons(uint ent)
    {
        uint veh = mem.U32(ent + (uint)GL.gentity_t.vehicle);
        uint def = VehDefOf(veh);
        XMemory z = Database.Memory;
        uint turret = veh + VH.turret;
        uint owner = VehOwnerEntity(ent);
        if (owner != 0 && mem.U32(owner + GE.client) is uint ownerClient && ownerClient != 0 && !VehClientWeaponsOnVehicle(ownerClient))
            return;                                                                             // 008636d2 00695df0
        uint weapon = mem.U32(ent + GL.gentity_t.s + GL.entityState_s.weapon);
        T6WeaponDef? weapDef = null;
        if ((weapon & 0xff) != 0)
        {
            weapDef = WeaponDefs.Def(weapon);                                                   // 00863700 005846f0
            ref int fireTime = ref mem.I32(turret + VTU.fireTime);
            if (fireTime > 0)
            {
                int reloadTime = WeaponDefs.Variant(weapon).iReloadTime;                        // 00863716: variant + 0x1e0
                bool wasBelow = fireTime <= reloadTime;
                fireTime -= 50;
                if (!wasBelow && fireTime <= reloadTime)
                    G_AddEvent(ent, 0x14, 0);                                                   // 00863739 005ce0f0
                if (fireTime <= 0)
                    G_AddEvent(ent, 0x15, 0);                                                   // 0086374f
            }
            else
                mem.I32(ent + GE.s_eFlags) &= ~0x40;                                            // 00863759
        }
        if (owner == 0)
        {
            mem.U32(ent + GE.s_lerp + GL.LerpEntityState.eFlags2) &= ~0x400000u;                // 00863769
            return;
        }
        uint client = VehOwnerClient(owner, 0x0086377d);
        if ((mem.U32(client + GL.playerState_s.eFlags) & 0x10000) != 0 || mem.I32(client + GL.playerState_s.vehiclePos) != 0)
            return;                                                                             // 0086379b, 008637a8
        bool fire = VehButton(client + (uint)GC.sess_cmd + GC.UserCmd.button_bits, VehDriverFireButton);   // 008637ae: [client + 0x5434] bit 29
        if (!fire)
            mem.I32(turret + VTU.weaponShotCount) = 0;                                          // 008637c0
        if (weapDef != null)
        {
            if (T6BgWeapons.GetFireType(WeaponDefs, weapon) == 7)                               // 008637dc 00573df0: minigun
            {
                float speed = VehMinigunSpin(ent, veh, weapDef, fire);                          // 008637ed..0086386e
                if (fire && 0.9f > speed)
                    fire = false;                                                               // 0086388a
            }
            if (weapDef.overheatWeapon != 0)
            {
                // 0086389d: the latched fire button of the client (client + 0x5690 bit 29) cools or heats the turret.
                bool held = VehButton(VehClientButtons(client), VehDriverFireButton);
                int dt = level_time - LevelI32(GL.level_locals_t.previousTime);
                if (!(held && !weapDef.coolWhileFiring && mem.I32(turret + VTU.overheating) != 1 && !(mem.F32(client + GL.playerState_s.leanf) > 0.0f)))
                {
                    float heat = mem.F32(turret + VTU.heatVal) - (float)dt * weapDef.cooldownRate * 0.001f;
                    mem.F32(turret + VTU.heatVal) = heat;
                    if (0.0f > heat)
                        mem.F32(turret + VTU.heatVal) = 0.0f;
                    if (weapDef.overheatEndVal >= mem.F32(turret + VTU.heatVal))
                        mem.I32(turret + VTU.overheating) = 0;                                  // 0086392f
                }
                if (held && mem.I32(turret + VTU.overheating) == 0 && mem.F32(client + GL.playerState_s.leanf) == 0.0f)
                {
                    float heat = (float)dt * weapDef.overheatRate * 0.001f + mem.F32(turret + VTU.heatVal);
                    mem.F32(turret + VTU.heatVal) = heat;
                    if (heat >= 100.0f)
                    {
                        if (!string.IsNullOrEmpty(weapDef.overheatSound))
                            G_Sound(ent, T6SndHash.SND_HashName(B(weapDef.overheatSound)), 0);  // 008639b1 00651f20, 008639bb 004057e0
                        mem.I32(turret + VTU.overheating) = 1;
                        mem.F32(turret + VTU.heatVal) = 100.0f;
                    }
                }
            }
        }
        // 008639e1: the weapon can fire: the script is told (it calls fireweapon).
        if (mem.I32(turret + VTU.fireTime) <= 0 && weapon != 0 && (weapon & 0xff) != 0
            && !T6BgWeapons.ShotLimitReached(WeaponDefs, weapon, mem.I32(turret + VTU.weaponShotCount))   // 00863a06 004d2310
            && mem.I32(turret + VTU.overheating) == 0 && fire
            && (mem.U32(client + GL.playerState_s.pm_flags) & 0xc00) == 0 && (mem.U32(client + GL.playerState_s.otherFlags) & 0x400) == 0)
        {
            Scr_AddEntity(owner);                                                               // 00863a3a 006a4790
            VehNotify(ent, "turret_fire", 1);                                                   // 00863a4a
        }
        if (weapon != 0 && (weapon & 0xff) != 0)
            mem.I32(veh + VH.hasTarget) = 1;                                                    // 00863a60
        Vector3 viewOrigin = G_GetPlayerViewOrigin(client);                                     // 00863a70 00469d00
        Span<float> forward = stackalloc float[3], right = stackalloc float[3], up = stackalloc float[3], viewAngles = stackalloc float[3];
        VehPlayerViewAngles(client, viewAngles);
        GscVmMath.AngleVectors(viewAngles, forward, right, up);                                 // 00863a8f 0045a390
        float adsOffset = 0.0f;
        int driverGun = z.I32(def + VD.driverControlledGunPos);
        if (weapDef == null && driverGun >= 0)
        {
            T6WeaponDef gunDef = WeaponDefs.Def((uint)(z.U16(def + VD.gunnerWeaponIndex + (uint)driverGun * 2) & 0xff));
            if (gunDef != null)
                adsOffset = BG_CalcVehicleTurretWeaponPosOffset(mem.F32(client + GL.playerState_s.fWeaponPosFrac), gunDef).X;   // 005fbb20 (server 0086ec90)
        }
        int type = z.I16(def + VD.type);
        if (type != VEH_TYPE_HELICOPTER && type != VEH_TYPE_TANK)
        {
            float ahead = 300.0f - adsOffset;                                                   // 00863b23
            viewOrigin = new Vector3(forward[0] * ahead + viewOrigin.X, forward[1] * ahead + viewOrigin.Y, forward[2] * ahead + viewOrigin.Z);
        }
        var end = new Vector3(forward[0] * 10240.0f + viewOrigin.X, forward[1] * 10240.0f + viewOrigin.Y, forward[2] * 10240.0f + viewOrigin.Z);
        VehWriteVec(veh + VH.targetOrigin, end);
        T6Trace trace = G_LocationalTrace(viewOrigin, end, mem.U16(ent + GE.r_ownerNum) - 1, 0x280e893);   // 00863bf8 004a25f0
        if (1.0f > trace.Fraction)
            VehWriteVec(veh + VH.targetOrigin, new Vector3((end.X - viewOrigin.X) * trace.Fraction + viewOrigin.X,
                (end.Y - viewOrigin.Y) * trace.Fraction + viewOrigin.Y, (end.Z - viewOrigin.Z) * trace.Fraction + viewOrigin.Z));
        if (driverGun >= 0)
        {
            uint target = VehGunnerTarget(veh, driverGun);
            if (mem.I32(target + VGT_targetEnt) == 0x3ff)
            {
                T6WeaponDef gunDef = WeaponDefs.Def((uint)(z.U16(def + VD.gunnerWeaponIndex + (uint)driverGun * 2) & 0xff));   // 00863ca7
                if (gunDef.weapType == T6WeapType.WEAPTYPE_GAS)
                {
                    // 00863cb9: a flame gun aims 5000 units along the view pitched 6 degrees up.
                    Span<float> angles = [mem.F32(client + GL.playerState_s.viewangles) - 6.0f, mem.F32(client + GL.playerState_s.viewangles + 4),
                        mem.F32(client + GL.playerState_s.viewangles + 8)];
                    Span<float> gunForward = stackalloc float[3];
                    GscVmMath.AngleVectors(angles, gunForward, default, default);               // 00863cfd 0056bdc0
                    VehWriteVec(target + VGT_targetOrigin, new Vector3(gunForward[0] * 5000.0f + viewOrigin.X, gunForward[1] * 5000.0f + viewOrigin.Y,
                        gunForward[2] * 5000.0f + viewOrigin.Z));
                }
                else
                {
                    for (uint i = 0; i < 3; ++i)
                        mem.F32(target + VGT_targetOrigin + i * 4) = mem.F32(veh + VH.targetOrigin + i * 4);
                }
                VehWriteVec(target + VGT_targetOffset, Vector3.Zero);
                mem.I32(target + VGT_valid) = 1;                                                // 00863d96
            }
        }
        if (weapon == 0 || (weapon & 0xff) == 0 || type != VEH_TYPE_TANK)
            return;
        // 00863dc5: a tank: its muzzle flash tag must be in sight of its barrel, else the turret is blocked (flags bit 1).
        int flash = mem.I32(veh + VH.boneIndex + VT.flash);
        if (flash < 0)
            throw Com_Error(1, $"Player vehicle has no {s_vehFlashTags[0]}\n");                // 00863de5
        int barrel = mem.I32(veh + VH.boneIndex + VT.barrel);
        if (barrel < 0)
            throw Com_Error(1, "Player vehicle has no tag_barrel\n");                           // 00863e0c
        G_DObjGetWorldBoneIndexPos(ent, flash, out Vector3 flashPos);                           // 00863e21 00693470
        G_DObjGetWorldBoneIndexPos(ent, barrel, out Vector3 barrelPos);                         // 00863e40
        int hit = -1;
        var ctx = new SightContext((uint)mem.I32(ent + GE.clipmask), PassEntityNum0: mem.I32(ent + GE.s_number), StaticModels: false, Locational: false);   // 00863e5e 005704d0
        Span<float> from = [barrelPos.X, barrelPos.Y, barrelPos.Z], to = [flashPos.X, flashPos.Y, flashPos.Z];
        if (!SV_SightTracePoint(ref hit, from, to, ctx))                                        // 00863e8d 00441c10
            mem.I32(turret + VTU.flags) |= 1;                                                   // 00863e99
    }

    // ===== t6mp 005fbb20: BG_CalcVehicleTurretWeaponPosOffset(positionFrac, weapDef, outOffset) (server 0086ec90) =====
    static Vector3 BG_CalcVehicleTurretWeaponPosOffset(float positionFrac, T6WeaponDef weapDef)
    {
        float angle = positionFrac * MathF.PI - MathF.PI * 0.5f;
        float frac = (MathF.Sin(angle) + 1.0f) * 0.5f;
        float x = (weapDef.vDuckedOfs.X - weapDef.vProneOfs.X) * frac + weapDef.vProneOfs.X;
        float y = (weapDef.vDuckedOfs.Y - weapDef.vProneOfs.Y) * frac + weapDef.vProneOfs.Y;
        float zDelta = weapDef.vDuckedOfs.Z - weapDef.vProneOfs.Z;
        float z = MathF.Pow(frac, zDelta < 0.0f ? 5.0f : 0.2f) * zDelta + weapDef.vProneOfs.Z;
        return new Vector3(x, y, z);
    }

    void VehWriteVec(uint address, Vector3 v)
    {
        mem.F32(address) = v.X;
        mem.F32(address + 4) = v.Y;
        mem.F32(address + 8) = v.Z;
    }

    /// <summary>G_GetPlayerViewAngleVectors' angles (t6mp 0045a390): the angles of the missile a client controls, else ps.viewangles.</summary>
    void VehPlayerViewAngles(uint client, Span<float> angles)
    {
        uint source = G_IsClientControlledMissile(client)
            ? T6GameMemory.Ent(mem.I16(client + GL.playerState_s.viewlocked_entNum)) + GE.r_currentAngles
            : client + GL.playerState_s.viewangles;
        for (uint i = 0; i < 3; ++i)
            angles[(int)i] = mem.F32(source + i * 4);
    }

    // The minigun spin of a vehicle (t6mp 008637ed..0086386e, 0086357e..00863603): the trigger sets s.lerp.eFlags2 0x400000
    // and spins up over the weapon's iSpinUpTime, releasing it spins down over iSpinDownTime (50 ms a think; clamped to
    // [0, 1] by 00679250). The new vehicle_t.minigunRotationSpeed.
    float VehMinigunSpin(uint ent, uint veh, T6WeaponDef weapDef, bool fire)
    {
        float step;
        if (fire)
        {
            mem.U32(ent + GE.s_lerp + GL.LerpEntityState.eFlags2) |= 0x400000;
            step = 1.0f / (float)weapDef.iSpinUpTime;
        }
        else
        {
            mem.U32(ent + GE.s_lerp + GL.LerpEntityState.eFlags2) &= ~0x400000u;
            step = -1.0f / (float)weapDef.iSpinDownTime;
        }
        float speed = VehClamp(step * VehSpinFrame + mem.F32(veh + VH.minigunRotationSpeed), 0.0f, 1.0f);
        mem.F32(veh + VH.minigunRotationSpeed) = speed;
        return speed;
    }

    /// <summary>The spin step's milliseconds a think as the image holds it (t6mp 00bfebcc: 0x42480001).</summary>
    static readonly float VehSpinFrame = BitConverter.UInt32BitsToSingle(0x42480001);

    // ===== t6mp 00860220: a burst the weapon still has to finish (shotCount in esi) =====
    // Not for full auto (0), minigun (7) or fire type 9, nor before the first shot; else while the shot limit is not reached.
    bool VehBurstPending(uint weapon, int shotCount)
    {
        int fireType = T6BgWeapons.GetFireType(WeaponDefs, weapon);                             // 00860225 00573df0
        if (fireType == 0 || fireType == 7 || fireType == 9 || shotCount == 0)
            return false;
        return !T6BgWeapons.ShotLimitReached(WeaponDefs, weapon, shotCount);                    // 00860262 004d2310
    }

    // ===== t6mp 00863230: VEH_UpdateGunnerWeapons(ent, gunner in edi, msec) (server VEH_UpdateGunnerWeaponsAll 0060ad40, one gunner) =====
    // Nothing for a dead vehicle or a def without that gunner weapon. The fire timer runs down (an idle timer clears the
    // gunner's firing bit, s.un2 0x20 << gunner). The player on the gun is the occupant of seat gunner + 1, or the driver
    // (with the gun button 0x23) for the def's driver-controlled gun. An overheat weapon cools while nobody holds its
    // trigger (00863160) and "gunner_turret_stop_overheat" is notified when it falls to its end value; it heats while the
    // trigger is held or a burst runs (008631d0) and overheats at 100 ("gunner_turret_overheat", the overheat sound).
    // A client on the gun (not ps.eFlags 0x10000) then fires: a minigun spins first (0.9 of its speed), an overheated
    // gun only finishes its burst; with the timer at 0 and the shot limit not reached VEH_FireGunnerWeapon.
    void VEH_UpdateGunnerWeapons(uint ent, int gunner, int msec)
    {
        uint veh = mem.U32(ent + (uint)GL.gentity_t.vehicle);
        uint def = VehDefOf(veh);
        XMemory z = Database.Memory;
        if (0.0f >= (float)mem.I32(ent + GE.health))
            return;
        if (z.U16(def + VD.gunnerWeaponIndex + (uint)gunner * 2) == 0)
            return;                                                                             // 0086327e
        uint turret = VehGunnerTurret(veh, gunner);
        if (mem.I32(turret + VTU.fireTime) <= 0)
            mem.U16(ent + VehUn2) &= (ushort)~(0x20 << gunner);                                 // 00863294
        mem.I32(turret + VTU.fireTime) -= msec;
        if (mem.I32(turret + VTU.fireTime) < 0)
            mem.I32(turret + VTU.fireTime) = 0;
        int button = 0;
        int seatEnt = mem.I32(veh + VH.seats + (uint)(gunner + 1) * 4);                         // 008632bc: veh + 0x728 + gunner * 4
        uint player = seatEnt is 0x3ff or 0x3fe ? 0 : T6GameMemory.Ent(seatEnt);
        if (player == 0 && z.I32(def + VD.driverControlledGunPos) == gunner)
        {
            button = VehDriverGunButton;
            player = VEH_GetSeatOccupantEntity(veh, 0);                                         // 00863308 004156a0
        }
        uint weapon = (uint)(z.U16(def + VD.gunnerWeaponIndex + (uint)gunner * 2) & 0xff);
        T6WeaponDef weapDef = WeaponDefs.Def(weapon);                                           // 00863327 005846f0
        bool burst = VehBurstPending(weapon, mem.I32(turret + VTU.weaponShotCount));            // 00863335 00860220
        uint client = player == 0 ? 0 : VehOwnerClient(player, 0x0086316d);
        if (weapDef.overheatWeapon != 0)
        {
            int dt = level_time - LevelI32(GL.level_locals_t.previousTime);
            // 00863160: cool down unless a player holds the trigger of a weapon that does not cool while firing, is not
            // overheated and does not lean.
            bool cool = player == 0 || !VehButton(VehClientButtons(client), button) || weapDef.coolWhileFiring
                || mem.I32(turret + VTU.overheating) == 1 || mem.F32(client + GL.playerState_s.leanf) > 0.0f;
            if (cool)
            {
                float before = mem.F32(turret + VTU.heatVal);
                bool wasAbove = !(weapDef.overheatEndVal >= before);                            // 0086337f: jb
                float heat = before - (float)dt * weapDef.cooldownRate * 0.001f;
                mem.F32(turret + VTU.heatVal) = heat;
                if (0.0f > heat)
                    mem.F32(turret + VTU.heatVal) = 0.0f;
                if (weapDef.overheatEndVal >= mem.F32(turret + VTU.heatVal))
                {
                    mem.I32(turret + VTU.overheating) = 0;
                    if (wasAbove)
                        VehNotify(ent, "gunner_turret_stop_overheat", 0);                       // 008633e7
                }
            }
            // 008631d0: heat up while a player on a gun that is not overheated holds the trigger (or finishes a burst)
            // and does not lean.
            bool heatUp = player != 0 && mem.I32(turret + VTU.overheating) != 1
                && (VehButton(VehClientButtons(client), button) || burst) && !(mem.F32(client + GL.playerState_s.leanf) > 0.0f);
            if (heatUp)
            {
                float heat = (float)dt * weapDef.overheatRate * 0.001f + mem.F32(turret + VTU.heatVal);
                mem.F32(turret + VTU.heatVal) = heat;
                if (heat >= 100.0f)
                {
                    if (mem.I32(turret + VTU.overheating) == 0 && !string.IsNullOrEmpty(weapDef.overheatSound))
                        G_Sound(ent, T6SndHash.SND_HashName(B(weapDef.overheatSound)), 0);      // 0086345e 00651f20, 0086346c 004057e0
                    mem.I32(turret + VTU.overheating) = 1;
                    mem.F32(turret + VTU.heatVal) = 100.0f;
                    VehNotify(ent, "gunner_turret_overheat", 0);                                // 0086349d
                }
            }
        }
        if (player == 0 || (mem.U32(client + GL.playerState_s.eFlags) & 0x10000) != 0)
            return;                                                                             // 008634ab, 008634c1
        bool pressed = VehButton(VehClientButtons(client), button);                             // 00863529..00863550
        if (!pressed && !burst)
            mem.I32(turret + VTU.weaponShotCount) = 0;                                          // 0086355e
        bool mayFire;
        if (T6BgWeapons.GetFireType(WeaponDefs, weapon) == 7)                                   // 0086356d 00573df0
        {
            float speed = VehMinigunSpin(ent, veh, weapDef, pressed);                           // 0086357e..00863603
            mayFire = pressed && !(0.9f > speed) && mem.I32(turret + VTU.overheating) == 0;      // 00863609..0086362d
        }
        else
            mayFire = pressed && mem.I32(turret + VTU.overheating) == 0;                        // 0086361f..0086362d
        if (!mayFire && !burst)
            return;                                                                             // 0086362f
        if (mem.I32(turret + VTU.fireTime) != 0)
            return;                                                                             // 00863636
        if (T6BgWeapons.ShotLimitReached(WeaponDefs, weapon, mem.I32(turret + VTU.weaponShotCount)))   // 00863647 004d2310
            return;
        VEH_FireGunnerWeapon(ent, gunner, player);                                              // 0086365e 00515b30
    }

    // ===== t6mp 0062de60: G_TraceBulletPathForVehTurret(ent, trace, gunner) (server 005aea50) =====
    // A line of 500 units along the gunner's flash tag against the vehicle's own model (the entity's DObj, mask 0x280e833):
    // whether the gunner would shoot its own vehicle. The fraction (1: free).
    float G_TraceBulletPathForVehTurret(uint ent, int gunner)
    {
        uint veh = mem.U32(ent + (uint)GL.gentity_t.vehicle);
        uint tags = veh + VH.boneIndex + VT.gunnerTags + (uint)(gunner * GL.VehicleGunnerTags.Size);
        // 0062de80: the second flash tag while the gunner's last barrel was not the first, else the first.
        int bone = mem.I32(VehGunnerTurret(veh, gunner) + VTU.fireBarrel) != 0
            ? mem.I32(tags + GL.VehicleGunnerTags.flash2) : mem.I32(tags + GL.VehicleGunnerTags.flash);
        Span<float> m = stackalloc float[12];
        G_DObjGetWorldBoneIndexMatrix(ent, bone, m);                                            // 0062dea3 0041d1f0
        var start = new Vector3(m[9], m[10], m[11]);
        var end = new Vector3(m[0] * 500.0f + m[9], m[1] * 500.0f + m[10], m[2] * 500.0f + m[11]);
        T6ServerDObj? dobj = Com_GetServerDObj(mem.I32(ent + GE.s_number));                     // 0062df91 00459e30
        T6Trace trace = T6Trace.Clear;
        if (dobj != null)
            TraceDObjGeometry(ent, dobj, start, end, 0x280e833, ref trace);                     // 0062e01b 004432d0
        return trace.Fraction;
    }

    // ===== t6mp 00515b30: VEH_FireGunnerWeapon(ent, gunner, player) (server 0060a320) =====
    // One pull of a gunner weapon: every barrel of the pull (BG_GetWeaponFireBarrelInfo) fires from its flash tag
    // (tag_flash_gunnerN, the "a" tag for a later barrel). Nothing while the script disabled the gunner (flags 2), while a
    // minigun of a vehicle that is no helicopter has not spun up for its player, while the muzzle line hits the vehicle
    // itself (unless vehicle_selfCollision) or while a gunner player leans. A ground vehicle is jolted by the shot.
    // The shot is the player's (the seat's occupant, else the driver, else the vehicle itself) with the weapon's player
    // spread for a client and its AI spread otherwise: a bullet (Bullet_Fire), a projectile (the rocket launcher, at the
    // player's locked target or the gunner's script target, with the vehicle's velocity for a vehicle that is no
    // aircraft), a grenade launcher, or the flamethrower. Each barrel adds its fire event (0xca + gunner, 0xce + gunner
    // for a later barrel) carrying the shooter. The projectile entity of the last barrel is returned (0: none).
    internal uint VEH_FireGunnerWeapon(uint ent, int gunner, uint player)
    {
        uint veh = mem.U32(ent + (uint)GL.gentity_t.vehicle);
        uint def = VehDefOf(veh);
        XMemory z = Database.Memory;
        uint weaponIndexAddress = def + VD.gunnerWeaponIndex + (uint)gunner * 2;
        if (z.U16(weaponIndexAddress) == 0)
        {
            // 00515b80: the def's gunner weapon was not resolved when the def was registered: now, or ERR_DROP.
            uint nameAddress = z.U32(def + VD.gunnerWeapon + (uint)gunner * 4);
            string? name = nameAddress == 0 ? null : z.CString(nameAddress);
            ZoneW16(weaponIndexAddress, (ushort)((name == null ? 0 : G_GetWeaponForFullName(name)) & 0xff));   // 00515b88 006f80f0
            if (z.U16(weaponIndexAddress) == 0)
                throw Com_Error(1, $"Invalid gunner weapon specified for [{z.CString(z.U32(def + VD.name))}] gunner [{gunner}][{name}]\n");
        }
        uint weapon = (uint)(z.U16(weaponIndexAddress) & 0xff);
        uint turret = VehGunnerTurret(veh, gunner);
        if ((mem.U8(turret + VTU.flags) & 2) != 0)
            return 0;                                                                           // 00515bd2
        var wp = new T6WeaponParms { Weapon = weapon, Variant = WeaponDefs.Variant(weapon), Def = WeaponDefs.Def(weapon) };   // 00515bf9 006f1130
        int type = z.I16(def + VD.type);
        if (T6BgWeapons.GetFireType(WeaponDefs, weapon) == 7 && type != VEH_TYPE_HELICOPTER)    // 00515c06 00573df0
        {
            uint spinClient = player == 0 ? 0 : mem.U32(player + GE.client);
            if (spinClient == 0 || 1.0f > mem.F32(spinClient + GL.playerState_s.weaponSpinLerp))
                return 0;                                                                       // 00515c21..00515c3e
        }
        uint tags = veh + VH.boneIndex + VT.gunnerTags + (uint)(gunner * GL.VehicleGunnerTags.Size);
        string DefName() => z.CString(z.U32(def + VD.name));
        if (type != VEH_TYPE_PLANE && type != VEH_TYPE_HELICOPTER && type != VEH_TYPE_BOAT)
        {
            int flash = mem.I32(tags + GL.VehicleGunnerTags.flash);
            if (flash < 0)
                GscVm.Scr_Error(inst, $"Missing tag_flash_gunner{gunner + 1} for [{DefName()}]\n", false);   // 00515c7f
            Span<float> flashMatrix = stackalloc float[12];
            G_DObjGetWorldBoneIndexMatrix(ent, flash, flashMatrix);                             // 00515ca8 0041d1f0
            float joltTime = mem.F32(veh + VH.joltTime);
            if (joltTime == 0.0f || z.F32(def + VD.joltMaxTime) > joltTime)
            {
                Span<float> back = [-flashMatrix[0], -flashMatrix[1], -flashMatrix[2]];
                VEH_JoltBody(ent, back, z.F32(def + VD.joltIntensity), 0.0f, 0.0f);             // 00515d40 00674b20
            }
        }
        GTurretFireBarrels(wp.Def, mem.I32(turret + VTU.fireBarrel), out int firstBarrel, out int numBarrels);   // 00515d71 005cac40
        uint result = 0;
        Span<float> flashMtx = stackalloc float[12];
        Span<float> gunForward = stackalloc float[3];
        for (int i = 0; i < numBarrels; ++i)
        {
            int barrel = firstBarrel + i;
            mem.I32(turret + VTU.fireBarrel) = barrel;
            int bone, fireEvent;
            if (barrel > 0)
            {
                bone = mem.I32(tags + GL.VehicleGunnerTags.flash2);
                fireEvent = gunner + 0xce;
                if (bone < 0)
                    GscVm.Scr_Error(inst, $"Missing {s_vehGunnerFlash2Tags[gunner]} for vehicle {DefName()}\n", false);   // 00515e04
            }
            else
            {
                bone = mem.I32(tags + GL.VehicleGunnerTags.flash);
                fireEvent = gunner + 0xca;
                if (bone < 0)
                    GscVm.Scr_Error(inst, $"Missing {s_vehGunnerFlashTags[gunner]} for vehicle {DefName()}\n", false);
            }
            G_DObjGetWorldBoneIndexMatrix(ent, bone, flashMtx);                                 // 00515e2f 0041d1f0
            if (!Dvars.Dvar_GetBool(vehSelfCollisionDvar_ ??= Dvar("vehicle_selfCollision"))    // 00515e3a 00478710 (0324d74c)
                && G_TraceBulletPathForVehTurret(ent, gunner) != 1.0f)                          // 00515e50 0062de60
                return 0;
            uint target = VehGunnerTarget(veh, gunner);
            if (mem.U16(ent + GE.r_ownerNum) != 0 && numBarrels == 1 && mem.I32(veh + VH.targetEnt) == 0x3ff
                && wp.Def.weapType != T6WeapType.WEAPTYPE_BULLET && wp.Def.aimPadding > 0.0f && mem.I32(target + VGT_valid) != 0)
            {
                // 00515ed5: a projectile gun of an owned vehicle converges on the gunner's target point, by at most the
                // weapon's aim padding on each axis from where the flash tag points.
                Span<float> dir = [mem.F32(target + VGT_targetOrigin) - flashMtx[9], mem.F32(target + VGT_targetOrigin + 4) - flashMtx[10],
                    mem.F32(target + VGT_targetOrigin + 8) - flashMtx[11]];
                VehVec3Normalize(dir);                                                          // 00515f2b 004299a0
                Span<float> flashAngles = stackalloc float[3], dirAngles = stackalloc float[3], delta = stackalloc float[3];
                GscVmMath.vectoangles(flashMtx[..3], flashAngles);                              // 00515f3f 005cd2a0
                GscVmMath.vectoangles(dir, dirAngles);                                          // 00515f54
                float pad = wp.Def.aimPadding;
                delta[0] = VehClamp(VehAngleNormalize180Sse(flashAngles[0] - dirAngles[0]), -pad, pad);   // 00515f6b 00403b30, 00515fa0 00679250
                delta[1] = VehClamp(VehAngleNormalize180Sse(flashAngles[1] - dirAngles[1]), -pad, pad);
                delta[2] = 0.0f;
                for (int k = 0; k < 3; ++k)
                    flashAngles[k] = VehAngleNormalize180Sse(flashAngles[k] - delta[k]);        // 00515fee 00403b30
                GscVmMath.AngleVectors(flashAngles, gunForward, default, default);              // 00516004 0056bdc0
            }
            else
            {
                gunForward[0] = flashMtx[0];
                gunForward[1] = flashMtx[1];
                gunForward[2] = flashMtx[2];
            }
            wp.GunForward = new Vector3(gunForward[0], gunForward[1], gunForward[2]);
            wp.Forward = wp.GunForward;
            wp.Right = new Vector3(flashMtx[3], flashMtx[4], flashMtx[5]);
            wp.Up = new Vector3(flashMtx[6], flashMtx[7], flashMtx[8]);
            wp.MuzzleTrace = new Vector3(flashMtx[9], flashMtx[10], flashMtx[11]);
            // 0051610f: the shooter.
            uint shooter = player;
            if (shooter == 0)
            {
                int seatEnt = mem.I32(veh + VH.seats + (uint)(gunner + 1) * 4);
                shooter = seatEnt is 0x3ff or 0x3fe ? 0 : T6GameMemory.Ent(seatEnt);
                if (shooter == 0)
                    shooter = VEH_GetSeatOccupantEntity(veh, 0);                                // 00516140 004156a0
                if (shooter == 0)
                    shooter = ent;
            }
            uint client = mem.U32(shooter + GE.client);
            if (client != 0 && mem.I32(client + GL.playerState_s.vehiclePos) != 0)
            {
                wp.MuzzleTrace = G_GetPlayerViewOrigin(client);                                 // 0051616c 00469d00
                int seat = mem.I32(client + GL.playerState_s.vehiclePos);
                if (seat >= 1 && seat <= 4 && mem.F32(client + GL.playerState_s.leanf) > 0.0f)
                    return 0;                                                                   // 00516199
            }
            float spread = client != 0 ? wp.Def.playerSpread : wp.Def.aiSpread;                 // 005161aa / 005161b4
            switch (wp.Def.weapType)
            {
                case T6WeapType.WEAPTYPE_BULLET:
                    Bullet_Fire(shooter, spread, wp, ent, level_time + barrel);                 // 005161e5 00653e00
                    break;
                case T6WeapType.WEAPTYPE_PROJECTILE:
                {
                    // 005161f8: a vehicle that is no aircraft (00636cb0) hands the projectile its velocity.
                    Vector3 gunVel = Vector3.Zero;
                    if (!G_IsVehicleAircraft(def))
                    {
                        float take = wp.Def.fProjectileTakeParentVelocity;
                        gunVel = new Vector3(mem.F32(veh + VH.phys + VP.vel) * take, mem.F32(veh + VH.phys + VP.vel + 4) * take,
                            mem.F32(veh + VH.phys + VP.vel + 8) * take);
                    }
                    uint projectileTarget = 0;
                    Vector3 targetOffset = Vector3.Zero;
                    if (client != 0 && (mem.U8(client + GL.playerState_s.weapLockFlags) & 2) != 0)
                    {
                        projectileTarget = T6GameMemory.Ent(mem.I32(client + GL.playerState_s.weapLockedEntnum));   // 00516283
                        G_TargetGetOffset(projectileTarget, out targetOffset);                  // 0051629b 0040caa0
                    }
                    else if (mem.I32(target + VGT_targetEnt) != 0x3ff)
                    {
                        projectileTarget = T6GameMemory.Ent(mem.I32(target + VGT_targetEnt));   // 005162bf
                        targetOffset = new Vector3(mem.F32(target + VGT_targetOffset), mem.F32(target + VGT_targetOffset + 4),
                            mem.F32(target + VGT_targetOffset + 8));
                    }
                    if (projectileTarget != 0 && mem.U8(projectileTarget + GE.r_inuse) == 0)
                    {
                        projectileTarget = 0;                                                   // 00516301
                        targetOffset = Vector3.Zero;
                    }
                    result = Weapon_RocketLauncher_Fire(shooter, weapon, spread, wp, gunVel, projectileTarget, targetOffset, false);   // 00516339 00652ce0
                    break;
                }
                case T6WeapType.WEAPTYPE_GAS:
                    if (client != 0)
                        mem.U32(client + GL.playerState_s.eFlags) |= 0x40;                      // 00516376
                    throw Trap(0x006aeec0, "VEH_FireGunnerWeapon: Weapon_Flamethrower_Fire is not ported");   // 00516383
                case T6WeapType.WEAPTYPE_GRENADE:
                    result = Weapon_GrenadeLauncher_Fire(shooter, weapon, 0, wp, false);        // 005163a1 004d1850
                    break;
            }
            G_AddEvent(ent, fireEvent, mem.I32(shooter + GE.s_number));                         // 005163b7 005ce0f0
        }
        mem.I32(turret + VTU.weaponShotCount)++;                                                // 005163e6
        mem.I32(turret + VTU.fireTime) = T6BgWeapons.GetFireTime(WeaponDefs, weapon);           // 005163da 005d24b0
        mem.U16(ent + VehUn2) |= (ushort)(0x20 << gunner);                                      // 0051640a
        return result;
    }

    /// <summary>BG_GetWeaponFireBarrelInfo (t6mp 005cac40; GTurretFire.cs).</summary>
    static void GTurretFireBarrels(T6WeaponDef weapDef, int lastBarrel, out int firstBarrel, out int numBarrels) =>
        BG_GetWeaponFireBarrelInfo(weapDef, lastBarrel, out firstBarrel, out numBarrels);

    // ===== t6mp 00674b20: VEH_JoltBody(ent, dir, intensity, speedFrac, decel) (server 006059b0) =====
    // Only a non-Nitrous def with joltVehicle. The direction in the vehicle's frame gives the jolt's pitch (forward
    // component) and roll (minus the left component), normalised in the plane and scaled by the def's maximum body pitch
    // / roll times the intensity; the jolt time grows by the def's joltTime up to joltMaxTime; the wave restarts.
    // joltSpeed is the vehicle's speed times speedFrac, joltDecel the deceleration.
    internal void VEH_JoltBody(uint ent, ReadOnlySpan<float> dir, float intensity, float speedFrac, float decel)
    {
        uint veh = mem.U32(ent + (uint)GL.gentity_t.vehicle);
        uint def = VehDefOf(veh);
        XMemory z = Database.Memory;
        if (z.I32(def + VD.isNitrous) != 0 || z.I32(def + VD.joltVehicle) == 0)
            return;
        Span<float> angles = [mem.F32(veh + VH.phys + VP.angles), mem.F32(veh + VH.phys + VP.angles + 4), mem.F32(veh + VH.phys + VP.angles + 8)];
        Span<float> axis = stackalloc float[9];
        GscBuiltinsCommon.AnglesToAxis(angles, axis);                                           // 00674b67 004d01f0
        float jx = dir[0] * axis[0] + axis[1] * dir[1] + axis[2] * dir[2];
        float jy = -(dir[0] * axis[3] + axis[4] * dir[1] + axis[5] * dir[2]);
        mem.F32(veh + VH.joltDir) = jx;
        mem.F32(veh + VH.joltDir + 4) = jy;
        float time = z.F32(def + VD.joltTime) + mem.F32(veh + VH.joltTime);
        mem.F32(veh + VH.joltTime) = time;
        if (time > z.F32(def + VD.joltMaxTime))
            mem.F32(veh + VH.joltTime) = z.F32(def + VD.joltMaxTime);
        mem.F32(veh + VH.joltWave) = 0.0f;
        float length = MathF.Sqrt(jx * jx + jy * jy);
        float inv = 1.0f / (-length >= 0.0f ? 1.0f : length);
        jx = jx * inv;
        jy = jy * inv;
        mem.F32(veh + VH.joltDir) = z.F32(def + VD.maxBodyPitch) * intensity * jx;
        mem.F32(veh + VH.joltDir + 4) = z.F32(def + VD.maxBodyRoll) * intensity * jy;
        mem.F32(veh + VH.joltSpeed) = mem.F32(veh + VH.speed) * speedFrac;
        mem.F32(veh + VH.joltDecel) = decel;
    }

    // ===== t6mp 00661700: Launch_Vehicle(ent, damage, origin, dir, mod) (server 00617390) =====
    // Only for the means of death 3..6 and 0xf: a temp entity (event 0x5c) at the impulse vector (the direction, normalised
    // by the fast inverse square root, times phys_vehicleDamageFroceScale times the damage clamped to [50, 250]), carrying
    // the vehicle's number and the hit point relative to the vehicle in its position trajectory's delta.
    void Launch_Vehicle(uint ent, int damage, Vector3 origin, ReadOnlySpan<float> dir, int mod)
    {
        if (mod < 3 || (mod > 6 && mod != 0xf))
            return;
        damage = damage > 0xfa ? 0xfa : damage < 0x32 ? 0x32 : damage;
        float lengthSq = dir[1] * dir[1] + dir[0] * dir[0] + dir[2] * dir[2];
        float y = BitConverter.Int32BitsToSingle(0x5f3759df - (BitConverter.SingleToInt32Bits(lengthSq) >> 1));
        float inv = (1.5f - lengthSq * 0.5f * y * y) * y;                                       // 00661775..006617ae
        float scale = (float)((double)Dvars.Dvar_GetFloat(vehDamageForceDvar_ ??= Dvar("phys_vehicleDamageFroceScale")) * damage);   // 006617d1 005be6f0, fimul
        Span<float> impulse = [dir[0] * inv * scale, dir[1] * inv * scale, dir[2] * inv * scale];
        uint temp = G_TempEntity(impulse, 0x5c);                                                // 0066181b 006e8150
        mem.U16(temp + GL.entityState_s.otherEntityNum) = (ushort)mem.I32(ent + GE.s_number);
        uint delta = temp + GE.s_pos + (uint)GL.trajectory_t.trDelta;
        mem.F32(delta) = origin.X - mem.F32(ent + GE.r_currentOrigin);
        mem.F32(delta + 4) = origin.Y - mem.F32(ent + GE.r_currentOrigin + 4);
        mem.F32(delta + 8) = origin.Z - mem.F32(ent + GE.r_currentOrigin + 8);
    }

    // ===== t6mp 00860270: VEH_UpdateBody(ent in edi, def) (server 0060b2a0) =====
    // A jolt in progress (vehicle_t.joltTime > 0, non-Nitrous): the body pitch (the short at s.lerp.u.vehicle +0x18,
    // ANGLE2SHORT) and roll (the float at +4) are the jolt direction scaled by the remaining fraction of the def's
    // joltMaxTime, times the sine of the jolt wave when the def has waves; the time runs down 0.05 a think and the wave
    // advances by joltWaves * 0.05 * 360 degrees.
    void VEH_UpdateBody(uint ent, uint def)
    {
        uint veh = mem.U32(ent + (uint)GL.gentity_t.vehicle);
        if (mem.U32(veh + VH.nitrousVehicle) != 0)
            return;
        float joltTime = mem.F32(veh + VH.joltTime);
        if (!(joltTime > 0.0f))
            return;
        XMemory z = Database.Memory;
        float waves = z.F32(def + VD.joltWaves);                                                // def + 0x534
        float scale = joltTime / z.F32(def + VD.joltMaxTime);                                    // def + 0x52c
        if (waves != 0.0f)
            scale = SpawnLibm.sinf(mem.F32(veh + VH.joltWave) * 0.017453292f) * scale;           // 008602cd 00a742b4
        mem.U16(ent + VehLerp + 0x18) = (ushort)VehAngleToShort(mem.F32(veh + VH.joltDir) * scale);   // 00860354: [ent + 0x6c]
        mem.F32(ent + VehLerp + 4) = mem.F32(veh + VH.joltDir + 4) * scale;                     // 00860364: [ent + 0x58]
        mem.F32(veh + VH.joltTime) = mem.F32(veh + VH.joltTime) - 0.05f;
        mem.F32(veh + VH.joltWave) = z.F32(def + VD.joltWaves) * 0.05f * 360.0f + mem.F32(veh + VH.joltWave);
    }

    // ===== t6mp 00860550: the rotor arms of a quad rotor def (ent in edi) =====
    // Only for a def with vehHelicopterQuadRotor (+0x4f8): BG_CalculateRotorArms (00417df0) with scale 1, or -0.1 dead.
    void VEH_UpdateRotorArms(uint ent)
    {
        uint veh = mem.U32(ent + (uint)GL.gentity_t.vehicle);
        uint def = VehDefOf(veh);
        if (Database.Memory.I32(def + VD.vehHelicopterQuadRotor) == 0)
            return;
        BG_CalculateRotorArms(def, veh + VH.phys + VP.vel, veh + VH.phys + VP.angles, veh + VH.phys + VP.rotVel, ent,
            mem.I32(ent + GE.health) > 0 ? 1.0f : -0.1f);
    }

    // ===== t6mp 00417df0: BG_CalculateRotorArms(def, velocity, angles, angVelocity, s, scale) (server 008375f0) =====
    // The four arm angles of a quad rotor, as shorts in the entity state's rotor slots (s.lerp.u.vehicle rotors: entity
    // +0x5e, +0x62, +0x66, +0x6a): from the forward and sideways speed as fractions of the def's maxSpeed (each clamped to
    // [-1, 1], times maxRotorArmMovementAngle) and the yaw rate as a fraction of rotRate (times maxRotorArmRotationAngle).
    // The forward and yaw terms are scaled; the sideways term is not. (The two float factors 01048f40 / 01048f44 the body
    // multiplies by are 1.0 in the image and have no writer.)
    void BG_CalculateRotorArms(uint def, uint velocity, uint angles, uint angVelocity, uint s, float scale)
    {
        XMemory z = Database.Memory;
        Span<float> a = [mem.F32(angles), mem.F32(angles + 4), mem.F32(angles + 8)];
        Span<float> forward = stackalloc float[3], right = stackalloc float[3];
        GscVmMath.AngleVectors(a, forward, right, default);                                     // 00417e04 0056bdc0
        float vx = mem.F32(velocity), vy = mem.F32(velocity + 4);
        float forwardSpeed = vx * forward[0] + vy * forward[1];
        float back = -forwardSpeed;
        float sideY = back * forward[1] + vy;
        float sideX = forward[0] * back + vx;
        float rightSpeed = right[1] * sideY + right[0] * sideX;
        float yawFrac = VehClamp(-1.0f / z.F32(def + VD.rotRate) * mem.F32(angVelocity + 4) * 1.0f, -1.0f, 1.0f);
        float yawTerm = z.F32(def + VD.maxRotorArmRotationAngle) * yawFrac;
        float inv = 1.0f / z.F32(def + VD.maxSpeed);
        float forwardTerm = z.F32(def + VD.maxRotorArmMovementAngle) * VehClamp(inv * forwardSpeed * 1.0f, -1.0f, 1.0f);
        float rightTerm = z.F32(def + VD.maxRotorArmMovementAngle) * VehClamp(inv * rightSpeed * 1.0f, -1.0f, 1.0f);
        yawTerm = yawTerm * scale;
        forwardTerm = forwardTerm * scale;
        float rightShort = rightTerm * AngleToShortScale;
        mem.I16(s + VehLerp + 0xa) = (short)(int)T6Angles.SseFloor((forwardTerm + yawTerm) * AngleToShortScale + rightShort + 0.5f);   // [s + 0x5e]
        mem.I16(s + VehLerp + 0xe) = (short)(int)T6Angles.SseFloor((yawTerm - forwardTerm) * AngleToShortScale + rightShort + 0.5f);   // [s + 0x62]
        mem.I16(s + VehLerp + 0x12) = (short)(int)T6Angles.SseFloor((forwardTerm + yawTerm - rightTerm) * AngleToShortScale + 0.5f);   // [s + 0x66]
        mem.I16(s + VehLerp + 0x16) = (short)(int)T6Angles.SseFloor((yawTerm - forwardTerm - rightTerm) * AngleToShortScale + 0.5f);   // [s + 0x6a]
    }

    // ===== t6mp 0063a0e0: the weapon of a vehicle seat (ent, seat) =====
    // Seat 0: the turret weapon (s.weapon). A gunner seat below the def's number of gunners: its gunner weapon by name
    // (BG_GetWeaponForFullName 006f80f0). Any other seat: none.
    internal uint VEH_GetSeatWeapon(uint ent, int seat)
    {
        uint def = VehDefOf(mem.U32(ent + (uint)GL.gentity_t.vehicle));
        if (seat == 0)
            return mem.U32(ent + GL.gentity_t.s + GL.entityState_s.weapon);
        XMemory z = Database.Memory;
        int gunner = seat - 1;
        if (gunner >= z.I32(def + VD.numberOfGunners))
            return 0;
        uint nameAddress = z.U32(def + VD.gunnerWeapon + (uint)gunner * 4);
        return nameAddress == 0 ? 0 : G_GetWeaponForFullName(z.CString(nameAddress));
    }

    // ===== t6mp 00868ff0: VEH_GetSeatFiringOriginAngles(ent in edi, seat in esi, origin, angles) (server 0061f380) =====
    // A seat without a weapon has none. The flash tag the seat fires from next (the driver: tag_flash of the turret's
    // current barrel; a gunner: its second flash tag while its last barrel was not the first): its world position and the
    // angles of its forward axis.
    internal bool VEH_GetSeatFiringOriginAngles(uint ent, int seat, out Vector3 origin, Span<float> angles)
    {
        origin = default;
        uint weapon = VEH_GetSeatWeapon(ent, seat);                                             // 00868ffa 0063a0e0
        if (weapon == 0 || (weapon & 0xff) == 0)
            return false;
        uint veh = mem.U32(ent + (uint)GL.gentity_t.vehicle);
        int bone;
        if (seat == 0)
            bone = mem.I32(veh + VH.boneIndex + VT.flash + (uint)mem.I32(veh + VH.turret + VTU.fireBarrel) * 4);
        else
        {
            uint tags = veh + VH.boneIndex + VT.gunnerTags + (uint)((seat - 1) * GL.VehicleGunnerTags.Size);
            bone = mem.I32(VehGunnerTurret(veh, seat - 1) + VTU.fireBarrel) != 0
                ? mem.I32(tags + GL.VehicleGunnerTags.flash2) : mem.I32(tags + GL.VehicleGunnerTags.flash);
        }
        if (bone < 0)
            return false;
        Span<float> m = stackalloc float[12];
        G_DObjGetWorldBoneIndexMatrix(ent, bone, m);                                            // 0086905a 0041d1f0
        GscVmMath.vectoangles(m[..3], angles);                                                  // 0086908d 005cd2a0
        origin = new Vector3(m[9], m[10], m[11]);
        return true;
    }

    // ===== t6mp 00579830: Scr_Vehicle_Controller(ent, partBits) (entityHandlers[0x19 / 0x1a].controller; server 00615c40) =====
    // The local tags (004dcb90: the bone's local rotation from the angles, no translation) the vehicle's entity state
    // drives: tag_body takes the body pitch (the short at s.lerp.u.vehicle +0x18) and roll (the float at +4) of a
    // non-Nitrous vehicle; tag_turret the gun yaw; tag_barrel the gun pitch; each gunner's turret tag its yaw and barrel
    // tag its pitch. tag_player is moved by the def's tagPlayerOffset when that is not zero (DObjSetLocalTag 005b6010).
    internal void Scr_Vehicle_Controller(uint ent)
    {
        uint veh = mem.U32(ent + (uint)GL.gentity_t.vehicle);
        uint def = VehDefOf(veh);
        uint tags = veh + VH.boneIndex;
        Span<float> angles = stackalloc float[3];
        if (mem.U32(veh + VH.nitrousVehicle) == 0)
        {
            angles[0] = (float)mem.I16(ent + VehLerp + 0x18) * VehShortToAngle;                 // 0057986c: [ent + 0x6c]
            angles[2] = mem.F32(ent + VehLerp + 4);                                             // 00579870: [ent + 0x58], the float bodyRoll
        }
        VehSetLocalTag(mem.I32(tags + VT.body), angles);                                        // 005798c5 004dcb90
        angles[0] = 0.0f;
        angles[1] = (float)mem.I16(ent + VehGunYaw) * VehShortToAngle;
        angles[2] = 0.0f;
        VehSetLocalTag(mem.I32(tags + VT.turret), angles);                                      // 00579931
        angles[0] = (float)mem.I16(ent + VehGunPitch) * VehShortToAngle;
        angles[1] = 0.0f;
        VehSetLocalTag(mem.I32(tags + VT.barrel), angles);                                      // 00579953
        for (uint gunner = 0; gunner < 4; ++gunner)
        {
            uint gunnerTags = tags + VT.gunnerTags + gunner * GL.VehicleGunnerTags.Size;
            angles[0] = 0.0f;
            angles[1] = (float)mem.I16(ent + VehGunnerAngles + gunner * 4 + 2) * VehShortToAngle;
            VehSetLocalTag(mem.I32(gunnerTags + GL.VehicleGunnerTags.turret), angles);          // 005799cd
            angles[0] = (float)mem.I16(ent + VehGunnerAngles + gunner * 4) * VehShortToAngle;
            angles[1] = 0.0f;
            VehSetLocalTag(mem.I32(gunnerTags + GL.VehicleGunnerTags.barrel), angles);          // 005799eb
        }
        int playerTag = mem.I32(tags + VT.player);
        if (playerTag < 0)
            return;
        XMemory z = Database.Memory;
        var offset = new Vector3(z.F32(def + VD.tagPlayerOffset), z.F32(def + VD.tagPlayerOffset + 4), z.F32(def + VD.tagPlayerOffset + 8));
        if (offset.X != 0.0f || offset.Y != 0.0f || offset.Z != 0.0f)
        {
            angles.Clear();
            DObjSetLocalTag(playerTag, offset, angles);                                         // 00579a51 005b6010
        }
    }

    /// <summary>A vehicle tag the controller turns (t6mp 004dcb90: 004ec890 takes the bone unless something set it, then the
    /// rotation writer 0042a2a0 with a zero translation); a tag the model does not have is skipped (the js at each site).</summary>
    void VehSetLocalTag(int boneIndex, ReadOnlySpan<float> angles)
    {
        if (boneIndex >= 0)
            DObjSetLocalTag(boneIndex, Vector3.Zero, angles);
    }
}
