using T6.Content.Gsc;

namespace T6.Game;

// ============================================================================
// player_die (t6mp 00522850, the die handler of the player entity handlers 13 and 14) and its helpers LookAtKiller
// (0051f450) and DeathGrenadeDrop (0082afd0), with the dispatch of the entity pain / die handlers (entityHandlers at
// 00d4d300). Ledger: Docs/T6Combat.md.
//
// Not ported (loud trap): the match recorder's death record (online).
// ============================================================================

internal sealed partial class T6ServerGame
{
    const uint PlayerDieHandler = 0x00522850;

    /// <summary>The die handler of an entity handler (entityHandlers[handler].die): the player's, or a loud trap.</summary>
    void CallDieHandler(uint address, uint targ, uint inflictor, uint attacker, int damage, int mod, uint weapon, float[]? dir, int hitLoc, int timeOffset)
    {
        if (DamageHandlerHook is { } hook)
        {
            hook("die", address, targ);
            return;
        }
        if (address == PlayerDieHandler)
        {
            player_die(targ, inflictor, attacker, damage, mod, weapon, dir, hitLoc, timeOffset);
            return;
        }
        if (address == TriggerDamageDieAddress)
        {
            Activate_trigger_damage(targ, attacker, damage, mod);                               // 0052bd64 006dfe90
            return;
        }
        if (address == VehicleDieAddress)
        {
            Scr_Vehicle_Die(targ, inflictor, attacker, damage, mod, weapon, dir, hitLoc, timeOffset);   // 0053b190 (GVehicleDamage.cs)
            return;
        }
        throw Trap(address, $"entityHandlers die {address:x8} is not ported (entity {mem.I32(targ + GE.s_number)} handler {mem.U8(targ + GE.handler)})");
    }

    /// <summary>The pain handler of an entity handler (entityHandlers[handler].pain): a loud trap (none of the ported handlers has one).</summary>
    void CallPainHandler(uint address, uint targ, uint attacker, int damage, float[]? point, int mod, float[]? dir, int hitLoc, uint weapon)
    {
        if (DamageHandlerHook is { } hook)
        {
            hook("pain", address, targ);
            return;
        }
        if (address == TriggerDamagePainAddress)
        {
            Activate_trigger_damage(targ, attacker, damage, mod);                               // 005554e4 006dfe90
            return;
        }
        if (address == VehiclePainAddress)
        {
            Scr_Vehicle_Pain(targ, attacker, damage, point, mod, dir, hitLoc, weapon);          // 00485e50 (GVehicleDamage.cs)
            return;
        }
        throw Trap(address, $"entityHandlers pain {address:x8} is not ported (entity {mem.I32(targ + GE.s_number)} handler {mem.U8(targ + GE.handler)})");
    }

    // ===== t6mp 00522850: player_die(self, inflictor, attacker, damage, mod, weapon, dir, hitLoc, psTimeOffset) =====
    // A frozen player (pm_flags 0x20000) loses its horizontal velocity. Only a live movement type (0, 1, 7, 8, 9) without
    // otherFlags bit 1 dies; the "flared_or_tabuned_death" and "death" notifies tell the script (the attacker is the turret's
    // operator for a turret kill); ps.dmgType records how it died; the death animation event gives the duration handed to
    // CodeCallback_PlayerKilled; the player becomes PM_DEAD (PM_DEAD_LINKED if it was PM_NORMAL_LINKED), with contents
    // 0x4000000 and takedamage; it turns towards its killer, leaves the AI's world, is unlinked and relinked with maxs.z 30 and
    // health 0, and its handler becomes 0x0f.
    void player_die(uint self, uint inflictor, uint attacker, int damage, int mod, uint weapon, float[]? dir, int hitLoc, int psTimeOffset)
    {
        uint client = mem.U32(self + GE.client);
        if ((mem.U32(client + GL.playerState_s.pm_flags) & 0x20000) != 0)
        {
            mem.F32(client + GL.playerState_s.velocity) = 0.0f;                                 // 00522872
            mem.F32(client + GL.playerState_s.velocity + 4) = 0.0f;
        }
        T6WeaponVariantDef? variant = WeaponDefs.VariantOrNull(weapon);                         // 0052288e 005846f0
        T6WeaponDef? def = variant?.WeapDef;
        string weaponName = def != null ? T6BgWeaponsAttach.GetWeaponName(WeaponDefs, weapon) : "none";   // 005228b0 00458190
        if (MatchRecorderRunning() && attacker != 0)
            MatchRecorderEntry(0x00549da0, "MatchRecordDeath");                                 // 005228f2
        int pmType = mem.I32(client + GL.playerState_s.pm_type);
        if (!(pmType is 0 or 1 or 7 or 8 or 9) || (mem.U32(client + GL.playerState_s.otherFlags) & 2) != 0)
            return;                                                                             // 0052290a..00522923
        ProfileCombatDeath(self);                                                               // opt-in combat benchmark only
        if ((mem.U32(client + GL.playerState_s.eFlags) & 0x300) != 0 && (mem.U32(client + GL.playerState_s.eFlags2) & 0x10000000) == 0)
        {
            uint locked = T6GameMemory.Ent(mem.I16(client + GL.playerState_s.viewlocked_entNum));
            if (mem.U32(locked + (uint)GL.gentity_t.pTurretInfo) != 0)
                G_ClientStopUsingTurret(locked);                                                // 0052295e 006d0980 (GTurretPlayer.cs)
        }
        if (attacker != 0 && mem.U16(attacker + GE.s_eType) == 0xb)
        {
            ushort owner = mem.U16(attacker + (uint)(GL.gentity_t.r + GL.entityShared_t.ownerNum));
            if (owner != 0)
                attacker = T6GameMemory.Ent(owner - 1);                                         // 00522984
        }
        bool flared = mem.F32(client + GL.playerState_s.visionSetLerpRatio) > 0.0010000000474974513f;   // 00522998 c5693c
        GscVm.Scr_AddInt(inst, mem.I32(client + GL.playerState_s.poisoned));                    // 005229b4
        GscVm.Scr_AddInt(inst, flared ? 1 : 0);
        AddEntityOrUndefined(attacker);                                                         // 005229c4 006a4790
        GscVm.Scr_NotifyNum(inst, mem.I32(self + GE.s_number), 0, scr_const["flared_or_tabuned_death"], 3);   // 005229d4 00415b40
        AddString(weaponName);                                                                  // 005229dc 0048f350
        GscVm.Scr_AddInt(inst, mod == Mod.HeadShot ? 1 : 0);                                    // 005229f4
        AddEntityOrUndefined(attacker);
        GscVm.Scr_NotifyNum(inst, mem.I32(self + GE.s_number), 0, scr_const["death"], 3);       // 00522a0b
        mem.I32(client + GL.playerState_s.dmgType) = PlayerDieDamageType(client, mod, def);     // 00522a13..00522b4d
        int animDuration = BG_AnimScriptEvent(client, AnimEtDeath, 0, 1);                       // 00522b70 00453db0
        mem.I32(client + GL.playerState_s.pm_type) = 0xb - (mem.I32(client + GL.playerState_s.pm_type) != 1 ? 1 : 0);   // 00522b7b
        mem.I32(client + GL.playerState_s.stats) = 0;                                           // 00522ba7
        Scr_PlayerKilled(self, inflictor, attacker, damage, mod, weapon, dir, hitLoc, psTimeOffset, animDuration);   // 00522bc9 00642500
        DeathGrenadeDrop(self);                                                                 // 00522bd1 0082afd0
        mem.U8(self + GE.takedamage) = 1;                                                       // 00522bdc
        mem.U32(self + GE.r_contents) = 0x4000000;
        if ((mem.U32(client + GL.playerState_s.eFlags2) & 0x10000000) != 0)
            return;                                                                             // 00522bf7
        if ((mem.U32(client + GL.playerState_s.linkFlags) & 4) != 0)
            return;                                                                             // 00522c04
        mem.F32(self + GE.r_currentAngles + 8) = 0.0f;                                          // 00522c10
        LookAtKiller(self, inflictor, attacker);                                                // 00522c18 0051f450
        mem.F32(client + GL.playerState_s.viewangles) = mem.F32(self + GE.r_currentAngles);     // 00522c1d
        mem.F32(client + GL.playerState_s.viewangles + 4) = mem.F32(self + GE.r_currentAngles + 4);
        mem.F32(client + GL.playerState_s.viewangles + 8) = mem.F32(self + GE.r_currentAngles + 8);
        mem.U32(self + (uint)(GL.gentity_t.s + GL.entityState_s.loopSoundId)) = 0;              // 00522c50
        mem.I16(self + (uint)(GL.gentity_t.s + GL.entityState_s.loopSoundFade)) = 0;
        Sentient_Dissociate(mem.U32(self + GL.gentity_t.sentient));
        if ((mem.U32(client + GL.playerState_s.eFlags) & 0x4000) != 0)
            UnlinkPlayerFromVehicle(self, 0, "player_die");                                     // 00522c79 00563d20 (GEntityLink.cs)
        SV_UnlinkEntity(self);                                                                  // 00522c87 0062f350
        mem.F32(self + GE.r_maxs + 8) = 30.0f;                                                  // 00522c8c be4204
        SV_LinkEntity(self);                                                                    // 00522c9d 004090a0
        mem.I32(self + GE.health) = 0;                                                          // 00522ca5
        mem.U8(self + GE.handler) = 0xf;                                                        // 00522cab
    }

    /// <summary>The damage type of a death (0x00522a13..0x00522b4d): like finishPlayerDamage's but the suicide of a grenade is 5 and a fall in the air is 8.</summary>
    int PlayerDieDamageType(uint client, int mod, T6WeaponDef? def)
    {
        switch (mod)
        {
            case Mod.Burned:
                return 2;
            case Mod.Grenade or Mod.GrenadeSplash or Mod.Projectile or Mod.ProjectileSplash or Mod.Explosive:
                return 5;
            case Mod.Melee or Mod.Bayonet:
                return (def ?? throw Trap(0x00522b13, "player_die: a melee death with no weapon definition (retail reads NULL)")).weapType == T6WeapType.WEAPTYPE_RIOTSHIELD ? 7 : 3;
            case Mod.HeadShot:
                return 4;
            case Mod.Suicide:
                return (def ?? throw Trap(0x00522a8f, "player_die: a suicide with no weapon definition (retail reads NULL)")).weapType == T6WeapType.WEAPTYPE_GRENADE ? 5 : 6;
            case Mod.Falling when mem.I32(client + GL.playerState_s.groundEntityNum) == 0x3ff:
                return 8;
            default:
            {
                int weapClass = (def ?? throw Trap(0x00522ae2, "player_die: a death with no weapon definition (retail reads NULL)")).weapClass;
                return weapClass is T6WeapClass.WEAPCLASS_SPREAD or T6WeapClass.WEAPCLASS_PISTOL_SPREAD ? 1 : 0;
            }
        }
    }

    // ===== t6mp 0051f450: LookAtKiller(self, inflictor, attacker) =====
    // stats[1] (the death-cam yaw) is the direction to the attacker (when it is not the player itself), else to the inflictor,
    // else the player's own yaw (truncated).
    void LookAtKiller(uint self, uint inflictor, uint attacker)
    {
        uint target = attacker;
        if (target == 0 || target == self)
        {
            target = inflictor;
            if (target == 0 || target == self)
            {
                mem.I32(mem.U32(self + GE.client) + GL.playerState_s.stats + 4) = (int)mem.F32(self + GE.r_currentAngles + 4);   // 0051f4e7
                return;
            }
        }
        float dx = mem.F32(target + GE.r_currentOrigin) - mem.F32(self + GE.r_currentOrigin);   // 0051f470
        float dy = mem.F32(target + GE.r_currentOrigin + 4) - mem.F32(self + GE.r_currentOrigin + 4);
        mem.I32(mem.U32(self + GE.client) + GL.playerState_s.stats + 4) = (int)T6PmoveShared.VecToYaw(dy, dx);   // 0051f4b7 005d9310, ftol
    }

    // ===== t6mp 0082afd0: DeathGrenadeDrop(ent) =====
    // A player dying while cooking a grenade lets go of it (GProjectile.cs).
    void DeathGrenadeDrop(uint ent) => DeathGrenadeDropImpl(ent);
}
