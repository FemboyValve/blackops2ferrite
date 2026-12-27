using System.Numerics;
using T6.Content.Gsc;
using TI = T6.Game.GL.TurretInfo;

namespace T6.Game;

// ============================================================================
// Turret firing, heat, sound and the bone controller (Docs/T6VehiclePort.md, group 2), transcribed from the t6mp bodies;
// the dedicated server's source_part128.cpp / source_part52.cpp / Misc\turret.cpp name them.
//
//   turret_UpdateOverheating   t6mp 0086fdb0 (self in esi, owner in edi)   server 0063f400
//   turret_UpdateSound         t6mp 0086e240 (self in edi)                 server 0063c270
//   turret_shoot               t6mp 004ab2a0: the owner (or the none entity) into turret_shoot_internal
//   turret_shoot_internal      t6mp 0086e0e0 (self in ecx, other in eax)   server 0063c060
//   Fire_Lead                  t6mp 0086dee0                               server 0063b180
//   Turret_FillWeaponParms     t6mp 0086dd40 (wp in esi, activator in edi) server 0063af80
//   BG_GetWeaponFireBarrelInfo t6mp 005cac40
//   turret_controller          t6mp 006c6310 (entityHandlers[0x11 / 0x12].controller)   server 0063f5d0
// ============================================================================

internal sealed partial class T6ServerGame
{
    /// <summary>TurretInfo.flags 0x4000: the turret does not shoot (t6mp 0086e0ec).</summary>
    const int TURRET_FLAG_NO_SHOOT = 0x4000;

    /// <summary>TurretInfo.flags 0x40000: a "tow" turret (setturrettype; Fire_Lead 0086dfd6 fires its rocket at the target).</summary>

    /// <summary>WEAPON_FIRETYPE_MINIGUN (t6mp 0086e29c: cmp eax, 7).</summary>
    const int WEAPON_FIRETYPE_MINIGUN = 7;

    /// <summary>s.lerp.u.turret.heatVal (+0x64) / overheating (+0x68).</summary>
    const uint TurretLerpHeatVal = TurretLerp + GL.LerpEntityStateTurret.heatVal;
    const uint TurretLerpOverheating = TurretLerp + GL.LerpEntityStateTurret.overheating;

    // ===== t6mp 0086fdb0: turret_UpdateOverheating(self, owner) (server 0063f400) =====
    // The turret cools at the weapon's cooldownRate (per second, over the frame's level time) unless a client owns it and
    // it is firing (s.lerp.eFlags 0x40) with a weapon that does not cool while firing; the heat never goes below 0; an
    // overheat weapon at or below its overheatEndVal stops overheating. A turret no client owns publishes its heat
    // (a fraction) and overheating in s.lerp.u.turret; a manned turret's are written by the player's code.
    internal void turret_UpdateOverheating(uint self, uint owner)
    {
        T6WeaponDef weapDef = WeaponDefs.Def(mem.U32(self + GL.gentity_t.s + GL.entityState_s.weapon));   // 0086fdba 005846f0
        bool ownerIsClient = owner != 0 && mem.U32(owner + GE.client) != 0;
        bool firing = ownerIsClient && (mem.U8(self + GE.s_eFlags) & 0x40) != 0;
        int dt = level_time - LevelI32(GL.level_locals_t.previousTime);                         // 0086fdd7
        if (!firing || weapDef.coolWhileFiring)
        {
            uint info = TurretInfoOf(self);
            mem.F32(info + TI.heatVal) -= (float)dt * weapDef.cooldownRate * 0.001f;
            if (0.0f > mem.F32(info + TI.heatVal))
                mem.F32(info + TI.heatVal) = 0.0f;
            if (weapDef.overheatWeapon != 0 && weapDef.overheatEndVal >= mem.F32(info + TI.heatVal))
                mem.U8(info + TI.overheating) = 0;
        }
        if (!ownerIsClient)
        {
            uint info = TurretInfoOf(self);
            mem.F32(self + TurretLerpHeatVal) = mem.F32(info + TI.heatVal) * 0.01f;             // 0086fe72
            mem.I32(self + TurretLerpOverheating) = mem.U8(info + TI.overheating);
        }
    }

    // ===== t6mp 0086e240: turret_UpdateSound(self) (server 0063c270) =====
    // "player": the turret's owner (r.ownerNum) is a client. A turret with a fire loop alias starts silent each think; while
    // its fire sound delay runs (and its fire type is not the minigun's) it plays the start alias once (the player's when a
    // client owns it and it has one, else the world's when no client owns it), loops the fire alias, and at the end of the
    // delay stops the loop and plays the loop-end alias; a turret that stopped rotating plays its rotate-stop alias.
    internal void turret_UpdateSound(uint self)
    {
        uint info = TurretInfoOf(self);
        ushort ownerNum = mem.U16(self + GE.r_ownerNum);
        bool player = ownerNum != 0 && mem.U32(T6GameMemory.Ent(ownerNum - 1) + GE.client) != 0;
        if (mem.U32(info + TI.fireSnd) != 0 || mem.U32(info + TI.fireSndPlayer) != 0)
        {
            mem.U32(self + GL.gentity_t.s + GL.entityState_s.loopSoundId) = 0;                  // 0086e280
            mem.U16(self + GL.gentity_t.s + GL.entityState_s.loopSoundFade) = 0;                // 0086e286
        }
        bool minigun = T6BgWeapons.GetFireType(WeaponDefs, mem.U32(self + GL.gentity_t.s + GL.entityState_s.weapon)) == WEAPON_FIRETYPE_MINIGUN;   // 0086e294 00573df0
        if (mem.I32(info + TI.fireSndDelay) > 0 && !minigun)
        {
            if (mem.I32(info + TI.sndIsFiring) == 0)
            {
                uint start = mem.U32(info + TI.startFireSndPlayer);
                if (start == 0 || !player)
                {
                    start = mem.U32(info + TI.startFireSnd);
                    if (start != 0 && player)
                        start = 0;                                                              // 0086e2d5: the world alias only without a client
                }
                if (start != 0)
                    G_Sound(self, start, 0);                                                    // 0086e2df 004057e0
                mem.I32(info + TI.sndIsFiring) = 1;
            }
            uint loop = mem.U32(info + TI.fireSndPlayer);
            if (loop == 0 || !player)
                loop = mem.U32(info + TI.fireSnd);
            mem.U32(self + GL.gentity_t.s + GL.entityState_s.loopSoundId) = loop;               // 0086e307
            mem.I32(info + TI.fireSndDelay) -= 50;
            if (mem.I32(info + TI.fireSndDelay) <= 0 && mem.U32(info + TI.loopFireEnd) != 0)
            {
                mem.U32(self + GL.gentity_t.s + GL.entityState_s.loopSoundId) = 0;
                uint end = mem.U32(info + TI.loopFireEndPlayer);
                if (end == 0 || !player)
                    end = mem.U32(info + TI.loopFireEnd);
                G_Sound(self, end, 0);                                                          // 0086e343
                mem.I32(info + TI.sndIsFiring) = 0;
            }
        }
        if (mem.I32(info + TI.turretRotateState) == 1)
        {
            uint stop = mem.U32(info + TI.rotateStopSndPlayer);
            if (stop == 0 || !player)
                stop = mem.U32(info + TI.rotateStopSnd);
            if (stop != 0)
                G_Sound(self, stop, 0);                                                         // 0086e378
            mem.I32(info + TI.turretRotateState) = 0;
            mem.I32(self + TurretLerpFlags) &= ~0x40;                                           // 0086e386
        }
    }

    // ===== t6mp 004ab2a0: turret_shoot(self) =====
    // turret_shoot_internal with the turret's owner (r.ownerNum), or the none entity when it has none.
    internal void turret_shoot(uint self)
    {
        ushort ownerNum = mem.U16(self + GE.r_ownerNum);
        turret_shoot_internal(self, T6GameMemory.Ent(ownerNum == 0 ? T6GameMemory.ENTITYNUM_NONE : ownerNum - 1));
    }

    // ===== t6mp 0086e0e0: turret_shoot_internal(self, other) (server 0063c060) =====
    // Nothing for a turret that must not shoot (flags 0x4000). The fire sound delay is three fire times. A client's shot:
    // Fire_Lead; a client in weapon state 0x2d gets the weapon-jitter view lock (ps.viewlocked 2) and loses one round of
    // its clip; else a client on a turret (ps.eFlags 0x300) gets the view lock and an overheat weapon heats by its
    // overheatRate (no cap here). A shot without a client: s.lerp.u.turret.flags bit 0x20 cleared, Fire_Lead, the heat
    // (any weapon) capped at 100.
    internal void turret_shoot_internal(uint self, uint other)
    {
        uint info = TurretInfoOf(self);
        if ((mem.I32(info + TI.flags) & TURRET_FLAG_NO_SHOOT) != 0)
            return;
        uint weapon = mem.U32(self + GL.gentity_t.s + GL.entityState_s.weapon);
        mem.I32(info + TI.fireSndDelay) = T6BgWeapons.GetFireTime(WeaponDefs, weapon) * 3;      // 0086e100 005d24b0
        uint client = mem.U32(other + GE.client);
        int dt = level_time - LevelI32(GL.level_locals_t.previousTime);
        if (client != 0)
        {
            Fire_Lead(self, other);                                                             // 0086e123
            if (mem.I32(client + GL.playerState_s.weaponstate) == 0x2d)
            {
                var ps = LoadPlayerState(other);
                T6BgWeaponsAmmo.AddAmmoToClip(WeaponDefs, ps, ps.WeaponData, -1);               // 0086e156 005179e0
                StorePlayerState(other, ps);
                mem.I32(client + GL.playerState_s.viewlocked) = 2;                              // 0086e13c
                return;
            }
            if ((mem.U32(client + GL.playerState_s.eFlags) & 0x300) != 0)
                mem.I32(client + GL.playerState_s.viewlocked) = 2;                              // 0086e16d
            T6WeaponDef weapDef = WeaponDefs.Def(mem.U32(self + GL.gentity_t.s + GL.entityState_s.weapon));
            if (weapDef.overheatWeapon == 0)
                return;
            uint current = TurretInfoOf(self);
            mem.F32(current + TI.heatVal) = (float)dt * weapDef.overheatRate * 0.001f + mem.F32(current + TI.heatVal);
            return;
        }
        mem.I32(self + TurretLerpFlags) &= ~0x20;                                               // 0086e1c9
        Fire_Lead(self, other);                                                                 // 0086e1cd
        {
            T6WeaponDef weapDef = WeaponDefs.Def(mem.U32(self + GL.gentity_t.s + GL.entityState_s.weapon));
            uint current = TurretInfoOf(self);
            mem.F32(current + TI.heatVal) = (float)dt * weapDef.overheatRate * 0.001f + mem.F32(current + TI.heatVal);
            if (mem.F32(current + TI.heatVal) >= 100.0f)
                mem.F32(current + TI.heatVal) = 100.0f;                                         // 0086e232
        }
    }

    // ===== t6mp 005cac40: BG_GetWeaponFireBarrelInfo(weapDef, lastBarrel, &firstBarrel, &numBarrels) =====
    // By WeaponDef.barrelType (+0x38; the jump table 005cad00): 0 one barrel; 1 two at once; 2 two alternating; 3 four at once;
    // 4 four in turn; 5 four, two at a time. Any other type writes nothing in retail (the caller reads its stack): a trap.
    internal static void BG_GetWeaponFireBarrelInfo(T6WeaponDef weapDef, int lastBarrel, out int firstBarrel, out int numBarrels)
    {
        switch (weapDef.barrelType)
        {
            case 0: firstBarrel = 0; numBarrels = 1; break;
            case 1: firstBarrel = 0; numBarrels = 2; break;
            case 2: firstBarrel = (lastBarrel + 1) % 2; numBarrels = 1; break;
            case 3: firstBarrel = 0; numBarrels = 4; break;
            case 4: firstBarrel = (lastBarrel + 1) % 4; numBarrels = 1; break;
            case 5: firstBarrel = (lastBarrel + 1) % 4; numBarrels = 2; break;
            default: throw Trap(0x005cac40, $"BG_GetWeaponFireBarrelInfo: barrel type {weapDef.barrelType} (retail leaves the barrel range unset)");
        }
    }

    // ===== t6mp 0086dd40: Turret_FillWeaponParms(ent, weapon) with wp in esi and the activator in edi (server 0063af80) =====
    // The turret's tag_flash (none: ERR_DROP). A client activator shoots along its view (G_GetPlayerViewAngleVectors
    // 0045a390) from the point on that line as far from its view origin (G_GetPlayerViewOrigin 00469d00) as the flash tag
    // is; anything else shoots along the tag from the tag.
    internal void Turret_FillWeaponParms(uint ent, uint activator, T6WeaponParms wp)
    {
        Span<float> flashTag = stackalloc float[12];
        if (!G_DObjGetWorldTagMatrix(ent, scr_const["tag_flash"], flashTag))                    // 0086dd56 00527810
            throw Com_Error(1, $"Couldn't find tag_flash on turret (entity {mem.I32(ent + GE.s_number)}, classname '{ScriptStringForFormat(mem.U16(ent + GE.classname))}').\n");
        uint client = mem.U32(activator + GE.client);
        if (client != 0)
        {
            Vector3 viewOrigin = G_GetPlayerViewOrigin(client);                                 // 0086dd9b 00469d00
            Span<float> angles = stackalloc float[3], forward = stackalloc float[3], right = stackalloc float[3], up = stackalloc float[3];
            if (G_IsClientControlledMissile(client))                                            // 0086ddaa 0045a390
            {
                uint controlled = T6GameMemory.Ent(mem.I16(client + GL.playerState_s.viewlocked_entNum));
                for (int i = 0; i < 3; ++i)
                    angles[i] = mem.F32(controlled + GE.r_currentAngles + (uint)i * 4);
            }
            else
            {
                for (int i = 0; i < 3; ++i)
                    angles[i] = mem.F32(client + GL.playerState_s.viewangles + (uint)i * 4);
            }
            GscVmMath.AngleVectors(angles, forward, right, up);
            wp.Forward = new Vector3(forward[0], forward[1], forward[2]);
            wp.Right = new Vector3(right[0], right[1], right[2]);
            wp.Up = new Vector3(up[0], up[1], up[2]);
            wp.GunForward = wp.Forward;
            float dx = flashTag[9] - viewOrigin.X, dy = flashTag[10] - viewOrigin.Y, dz = flashTag[11] - viewOrigin.Z;
            float distance = MathF.Sqrt((dy * dy + dx * dx) + dz * dz);                         // 0086dde4..0086ddf8
            wp.MuzzleTrace = new Vector3(forward[0] * distance + viewOrigin.X, forward[1] * distance + viewOrigin.Y, forward[2] * distance + viewOrigin.Z);
            return;
        }
        wp.Forward = new Vector3(flashTag[0], flashTag[1], flashTag[2]);
        wp.Right = new Vector3(flashTag[3], flashTag[4], flashTag[5]);
        wp.Up = new Vector3(flashTag[6], flashTag[7], flashTag[8]);
        wp.GunForward = wp.Forward;
        wp.MuzzleTrace = new Vector3(flashTag[9], flashTag[10], flashTag[11]);
    }

    // ===== t6mp 0086dee0: Fire_Lead(ent, activator) (server 0063b180) =====
    // The shooter is the activator, or the turret itself for the none entity. s.lerp.eFlags |= 0x40, fireTime = the
    // weapon's fire time; then one shot per barrel of this pull (BG_GetWeaponFireBarrelInfo): a bullet weapon fires
    // Bullet_Fire with the player spread for a client activator, else the AI spread; a gas weapon the flamethrower; any other
    // the rocket launcher (a tow turret with a target or manual target fires from the turret at the registered target and
    // its offset); each shot adds event 0x38 (barrel 0) or 0x39 carrying the shooter's entity number.
    internal void Fire_Lead(uint ent, uint activator)
    {
        uint shooter = activator == T6GameMemory.Ent(T6GameMemory.ENTITYNUM_NONE) ? ent : activator;   // 0086def0
        uint info = TurretInfoOf(ent);
        uint weapon = mem.U32(ent + GL.gentity_t.s + GL.entityState_s.weapon);
        var wp = new T6WeaponParms { Weapon = weapon, Variant = WeaponDefs.Variant(weapon), Def = WeaponDefs.Def(weapon) };   // 0086df0b 006f1130
        BG_GetWeaponFireBarrelInfo(wp.Def, mem.I32(info + TI.fireBarrel), out int firstBarrel, out int numBarrels);   // 0086df26
        mem.I32(ent + GE.s_eFlags) |= 0x40;
        mem.I32(info + TI.fireTime) = T6BgWeapons.GetFireTime(WeaponDefs, weapon);              // 0086df34 005d24b0
        for (int i = 0; i < numBarrels; ++i)
        {
            mem.I32(info + TI.fireBarrel) = i + firstBarrel;
            Turret_FillWeaponParms(ent, shooter, wp);                                           // 0086df6d
            if (wp.Def.weapType == T6WeapType.WEAPTYPE_BULLET)
            {
                float spread = mem.U32(activator + GE.client) != 0 ? mem.F32(info + TI.playerSpread) : mem.F32(info + TI.aiSpread);
                Bullet_Fire(shooter, spread, wp, ent, level_time);                              // 0086dfb1 00653e00
            }
            else if (wp.Def.weapType == T6WeapType.WEAPTYPE_GAS)
            {
                Weapon_Flamethrower_Fire(ent, wp);                                              // 0086dfc9 006aeec0 (GWeaponFire.cs)
            }
            else
            {
                ushort targetNum = 0;
                if ((mem.I32(info + TI.flags) & TURRET_FLAG_TOW) != 0)
                {
                    targetNum = mem.U16(info + TI.target);
                    if (targetNum == 0)
                        targetNum = mem.U16(info + TI.manualTarget);
                }
                if (targetNum != 0)
                {
                    // 0086e00f: the target registry entry (G_TargetGetOffset's table 004e5b00, 32 entries) of the target.
                    uint target = T6GameMemory.Ent(targetNum - 1);
                    if (G_TargetGetOffset(target, out Vector3 targetOffset))
                        Weapon_RocketLauncher_Fire(ent, weapon, 0.0f, wp, Vector3.Zero, target, targetOffset, false);   // 0086e09f 00652ce0
                    else
                        Weapon_RocketLauncher_Fire(ent, weapon, 0.0f, wp, Vector3.Zero, 0, Vector3.Zero, false);
                }
                else
                    Weapon_RocketLauncher_Fire(shooter, weapon, 0.0f, wp, Vector3.Zero, 0, Vector3.Zero, false);
            }
            G_AddEvent(ent, mem.I32(info + TI.fireBarrel) == 0 ? 0x38 : 0x39, mem.I32(shooter + GE.s_number));   // 0086e0bd 005ce0f0
        }
    }

    // ===== t6mp 006c6310: turret_controller(self, partBits) (entityHandlers[0x11 / 0x12].controller; server 0063f5d0) =====
    // The gun angles of s.lerp.u.turret (pitch, yaw, the third angle) on the model's bones: tag_aim_pitch, when the model
    // has it, takes pitch - third as a local tag and the pitch of the aim bones is then 0; tag_aim (else tag_turret) and
    // tag_aim_animated take (pitch, yaw, 0) as control angles; tag_flash takes (third, 0, 0). A model with neither
    // tag_aim nor tag_turret only pitches tag_barrel (its yaw goes to bone 0xff, which DObjSetControlTagAngles ignores).
    internal void turret_controller(uint self)
    {
        Span<float> angles = stackalloc float[3];
        angles[0] = mem.F32(self + TurretGunAngles) - mem.F32(self + TurretGunAngles + 8);       // 006c6340
        angles[1] = 0.0f;
        angles[2] = 0.0f;
        int bone = SV_DObjGetBoneIndex(self, scr_const["tag_aim_pitch"]);                       // 006c635a 0050bd80
        if (bone >= 0)
        {
            DObjSetLocalTag(bone, Vector3.Zero, angles);                                        // 006c637e 005b6010
            angles[0] = 0.0f;
        }
        angles[1] = mem.F32(self + TurretGunAngles + 4);
        angles[2] = 0.0f;
        bone = SV_DObjGetBoneIndex(self, scr_const["tag_aim"]);                                 // 006c63b7
        if (bone < 0)
        {
            bone = SV_DObjGetBoneIndex(self, scr_const["tag_turret"]);                          // 006c63e0
            if (bone < 0)
            {
                Span<float> barrel = [angles[0], 0.0f, 0.0f];
                DObjSetControlTagAngles(SV_DObjGetBoneIndex(self, scr_const["tag_barrel"]), barrel);   // 006c642c, 006c6459 0059af00
                return;
            }
        }
        DObjSetControlTagAngles(bone, angles);                                                  // 006c6474
        DObjSetControlTagAngles(SV_DObjGetBoneIndex(self, scr_const["tag_aim_animated"]), angles);   // 006c648d, 006c649f
        angles[0] = mem.F32(self + TurretGunAngles + 8);
        angles[1] = 0.0f;
        DObjSetControlTagAngles(SV_DObjGetBoneIndex(self, scr_const["tag_flash"]), angles);     // 006c64cc, 006c64e1
    }
}
