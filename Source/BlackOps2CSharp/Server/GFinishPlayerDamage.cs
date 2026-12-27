using T6.Content.Gsc;

namespace T6.Game;

// ============================================================================
// finishPlayerDamage (t6mp 0082a240): the player method the gametype's damage callback ends with. It applies the (already
// scaled) damage to a player: the bullet-hit events, the damage blood and direction state, the health, the damage notify,
// last stand, knock-back, and the pain or die handler. Plus its helpers ApplyKnockBack (00824ba0) and Scr_PlayerLastStand
// (006ab480). Ledger: Docs/T6Combat.md. The last-stand gate LastStandPossible (t6mp 006f0e50, t6zm 0043b1d0) and the
// player methods that end last stand: reviveplayer, undolaststand, setlaststandprevweap (Docs/Status/Z-03b.md).
//
// Not ported (loud trap): a bullet impact without a point (retail reads uninitialised stack).
// ============================================================================

internal sealed partial class T6ServerGame
{
    void RegisterFinishPlayerDamage()
    {
        Method(0x0082a240, (g, e) => g.ScriptEnt_FinishPlayerDamage(e));
        Method(0x0082ac50, (g, e) => g.PlayerCmd_RevivePlayer(e));                             // reviveplayer (t6zm 00829380)
        Method(0x00825180, (g, e) => g.PlayerCmd_UndoLastStand(e));                            // undolaststand (t6zm 00823aa0)
        Method(0x00829920, (g, e) => g.PlayerCmd_SetLastStandPrevWeap(e));                     // setlaststandprevweap (t6zm 00828060)
    }

    /// <summary>ANIM_ET_DEATH (the death animation event) and the last-stand transitions (scriptAnimEventTypes_t).</summary>
    const int AnimEtDeath = 1, AnimEtStandToLastStand = 0x1c, AnimEtCrouchToLastStand = 0x1d, AnimEtProneToLastStand = 0x1e;

    /// <summary>holdrand (t6mp 00d51934): the seed of the animation script's random choices outside Pmove.</summary>
    uint animHoldrand_ = 0x89abcdef;
    /// <summary>The server game's irand / flrand seed holdrand (t6mp 00d51934, srand 00587b80; t6zm 00d47834, flrand 005d7090 /
    /// irand 00427aa0). The cgame steps its own seed (t6mp 00d631f8, t6zm 00d590d8; T6ServerGame.holdrand_d631f8).</summary>
    internal ref uint SharedHoldrand => ref animHoldrand_;

    // ===== BG_AnimScriptEvent(&g_pmove[clientNum], event, isContinue, force, &holdrand) (t6mp 00453db0) =====
    // The client's playerState is loaded into its pmove, the event runs through the pmove's animation script and the changes
    // go back to the client; the result is the forced animation duration, or -1.
    internal int BG_AnimScriptEvent(uint client, int scriptEvent, int isContinue, int force) =>
        BG_AnimScriptEvent(client, scriptEvent, isContinue, force, ref animHoldrand_);

    /// <summary>BG_AnimScriptEvent with the caller's holdrand (reviveplayer seeds a local one from level.time).</summary>
    internal int BG_AnimScriptEvent(uint client, int scriptEvent, int isContinue, int force, ref uint holdrand)
    {
        int clientNum = mem.I32(client + GL.playerState_s.clientNum);
        T6Pmove pm = g_pmove[clientNum];
        T6PlayerStateBridge.Load(mem, client, pm.Ps);
        int result = ServerPmove.AnimScriptEvent(pm, scriptEvent, isContinue, force, ref holdrand);
        T6PlayerStateBridge.Store(mem, client, pm.Ps);
        return result;
    }

    // ===== t6mp 00824ba0: ApplyKnockBack(ent, damage, dir, dflags, always) =====
    // Not with FL_NO_KNOCKBACK (flags 8) or damage flag 4; unless `always`, not for a player on a vehicle (pm_flags 0x4000) or
    // off the ground. The knock-back is damage * 0.3 (0.02 when prone: pm_flags 1; 0.15 when crouched: pm_flags 2), at most 60,
    // none for 0 or a spectator-ish eFlags 0x300; the velocity grows by dir * g_knockback * knockBack * 0.004 and a client
    // with no pm_time gets pm_time = clamp(knockBack * 2, 50, 200) with pm_flags 0x100 (no air control).
    void ApplyKnockBack(uint ent, int damage, ReadOnlySpan<float> dir, int dflags, bool always)
    {
        if ((mem.U32(ent + GE.flags) & 8) != 0 || (dflags & 4) != 0)
            return;                                                                             // 00824ba9..00824bbb
        uint client = mem.U32(ent + GE.client);
        if (!always)
        {
            if ((mem.U32(client + GL.playerState_s.pm_flags) & 0x4000) != 0)
                return;                                                                         // 00824bce
            if (mem.U16(ent + GE.s_groundEntityNum) == 0x3ff)
                return;                                                                         // 00824be0
        }
        uint pmFlags = mem.U32(client + GL.playerState_s.pm_flags);
        float scale = 0.3f;                                                                     // c43474
        if ((pmFlags & 1) != 0)
            scale = 0.02f;                                                                      // c00ae0
        else if ((pmFlags & 2) != 0)
            scale = 0.15f;                                                                      // c658c8
        int knock = (int)((float)damage * scale);                                               // 00824c18..00824c26
        if (knock > 0x3c)
            knock = 0x3c;
        else if (knock == 0)
            return;
        if ((mem.U32(client + GL.playerState_s.eFlags) & 0x300) != 0)
            return;                                                                             // 00824c46
        float kb = (float)(((double)DvarFloat("g_knockback") * knock) * (double)0.004f);       // 00824c56..00824c83: fimul, fmul c3fc78
        uint velocity = client + GL.playerState_s.velocity;
        mem.F32(velocity) = mem.F32(velocity) + dir[0] * kb;
        mem.F32(velocity + 4) = mem.F32(velocity + 4) + dir[1] * kb;
        mem.F32(velocity + 8) = mem.F32(velocity + 8) + dir[2] * kb;
        if (mem.I32(client + GL.playerState_s.pm_time) == 0)
        {
            int time = knock + knock;
            if (time < 0x32)
                time = 0x32;
            else if (time > 0xc8)
                time = 0xc8;
            mem.I32(client + GL.playerState_s.pm_time) = time;
            mem.U32(client + GL.playerState_s.pm_flags) |= 0x100;
        }
    }

    /// <summary>The hit location index of a constant string (t6mp 005f7710): its position in g_HitLocConstNames, 0 when unknown.</summary>
    int HitLocFromConst(ushort name)
    {
        for (int i = 0; i < HitLocCount; ++i)
        {
            if (hitLocConstNames_[i] == name)
                return i;
        }
        return 0;
    }

    /// <summary>IsBulletImpactMOD (t6mp 005cdf70): MOD_PISTOL_BULLET, MOD_RIFLE_BULLET, MOD_HEAD_SHOT.</summary>
    static bool IsBulletImpactMOD(int mod) => mod is Mod.PistolBullet or Mod.RifleBullet or Mod.HeadShot;

    /// <summary>The weapon is none (t6mp 004d1060): 0, or weapon index 0.</summary>
    static bool IsWeaponNone(uint weapon) => weapon == 0 || (weapon & 0xff) == 0;

    // ===== t6mp 0082a240: finishPlayerDamage(inflictor, attacker, damage, dflags, mod, weapon, point, dir, hitLoc, psOffsetTime, boneIndex) =====
    void ScriptEnt_FinishPlayerDamage(scr_entref_t entref)
    {
        uint targ = PlayerOfEntref(entref);                                                     // 0082a26f..0082a2ad
        uint inflictor = WorldEntity, attacker = WorldEntity;
        float[]? point = null, dir = null;
        int damage = GscVm.Scr_GetInt(inst, 2);                                                 // 0082a2b2
        if (damage <= 0)
            return;                                                                             // 0082a2c0
        uint client = mem.U32(targ + GE.client);
        int clientNum = mem.I32(client + GL.playerState_s.clientNum);
        if (g_pmove[clientNum].Gjk is null)
            return;                                                                             // 0082a2d8: g_pmove[n].ps is set by ClientThink_real
        if (GscVm.Scr_GetType(inst, 0) != 0 && GscVm.Scr_GetPointerType(inst, 0) == VarEntity)
            inflictor = SpawnScrGetEntity(0);                                                   // 0082a2e6
        if (GscVm.Scr_GetType(inst, 1) != 0 && GscVm.Scr_GetPointerType(inst, 1) == VarEntity)
            attacker = SpawnScrGetEntity(1);                                                    // 0082a311
        int dflags = GscVm.Scr_GetInt(inst, 3);                                                 // 0082a33f
        int mod = G_MeansOfDeathFromScriptParam(4);                                             // 0082a34a 0059dd70
        uint weapon = G_GetWeaponForFullName(S(GscVm.Scr_GetString(inst, 5)));                  // 0082a356 0054e990 -> 006f80f0
        if (GscVm.Scr_GetType(inst, 6) != 0)
        {
            point = new float[3];
            GscVm.Scr_GetVector(inst, 6, point);                                                // 0082a37a
        }
        if (GscVm.Scr_GetType(inst, 7) != 0)
        {
            dir = new float[3];
            GscVm.Scr_GetVector(inst, 7, dir);                                                  // 0082a3a1
        }
        int hitLoc = HitLocFromConst((ushort)GscVm.Scr_GetConstString(inst, 8));                // 0082a3b4 004c8ba0 -> 005f7710
        if (hitLoc == HitLocShield)
            return;                                                                             // 0082a3c9
        int psOffsetTime = GscVm.Scr_GetInt(inst, 9);                                           // 0082a3d4
        ushort boneIndex = (ushort)GscVm.Scr_GetInt(inst, 10);                                  // 0082a3e1
        if (mem.I32(client + GL.playerState_s.pm_type) == PmTypeDead)
            return;                                                                             // 0082a3f2
        float[] dirNormal = dir != null ? Vec3NormalizeTo(dir) : [0f, 0f, 0f];                  // 0082a413 006d1f00
        uint eFlags = mem.U32(client + GL.playerState_s.eFlags);
        int vehiclePos = mem.I32(client + GL.playerState_s.vehiclePos);
        if ((eFlags & 0x4000) != 0 && (mem.U32(client + GL.playerState_s.eFlags2) & 0x10000000) == 0 && vehiclePos is >= 1 and <= 4 &&
            mod is Mod.ProjectileSplash or Mod.GrenadeSplash)
            damage = (int)((double)DvarFloat("vehGunnerSplashDamage") * damage);               // 0082a46e 005be6f0, fimul, ftol

        uint hitEvent = 0;                                                                      // ebp: the first temp entity
        if (!IsWeaponNone(weapon) && WeaponDefs.Def(weapon).weapType == T6WeapType.WEAPTYPE_BULLET && IsBulletImpactMOD(mod))
        {
            if (point == null)
                throw Trap(0x0082a4ba, "finishPlayerDamage: a bullet impact without a point (retail reads an uninitialised vector)");
            T6WeaponDef def = WeaponDefs.Def(weapon);
            uint origin = targ + GE.r_currentOrigin;
            float[] offset = [point[0] - mem.F32(origin), point[1] - mem.F32(origin + 4), point[2] - mem.F32(origin + 8)];
            hitEvent = G_TempEntity(offset, 0x3e);                                              // 0082a4fd 006e8150
            mem.U32(hitEvent + (uint)(GL.gentity_t.s + GL.entityState_s.weapon)) = weapon;
            mem.U32(hitEvent + (uint)(GL.gentity_t.s + GL.entityState_s.eventParm)) = DirToByte(dirNormal);   // 0082a50f 0043d490
            mem.U8(hitEvent + (uint)(GL.gentity_t.s + GL.entityState_s.un1)) = (byte)((hitLoc == 2 ? 1 : 0) | 4);
            mem.U8(hitEvent + (uint)(GL.gentity_t.s + GL.entityState_s.surfType)) = 7;
            mem.U16(hitEvent + (uint)(GL.gentity_t.s + GL.entityState_s.index)) = boneIndex;
            mem.U16(hitEvent + (uint)(GL.gentity_t.s + GL.entityState_s.otherEntityNum)) = mem.U16(attacker + GE.s_number);
            mem.U16(hitEvent + (uint)(GL.gentity_t.s + GL.entityState_s.groundEntityNum)) = (ushort)entref.entnum;
            uint hitMask = hitEvent + (uint)(GL.gentity_t.s + GL.entityState_s.clientMask) + (uint)((clientNum >> 5) * 4);
            mem.U32(hitMask) |= 1u << (clientNum & 0x1f);                                       // hidden from the victim itself
            uint impact = G_TempEntity(point, 0x43 + (def.bRifleBullet ? 1 : 0));               // 0082a59c 006e8150
            mem.U32(impact + (uint)(GL.gentity_t.s + GL.entityState_s.weapon)) = weapon;
            mem.U8(impact + (uint)(GL.gentity_t.s + GL.entityState_s.surfType)) = 7;
            mem.U16(impact + (uint)(GL.gentity_t.s + GL.entityState_s.otherEntityNum)) = mem.U16(attacker + GE.s_number);
            mem.U8(impact + (uint)(GL.gentity_t.s + GL.entityState_s.clientNum)) = (byte)clientNum;
            uint impactMask = impact + (uint)(GL.gentity_t.s + GL.entityState_s.clientMask);
            mem.U32(impactMask) = 0xffffffffu;
            mem.U32(impactMask + (uint)((clientNum >> 5) * 4)) &= ~(1u << (clientNum & 0x1f));   // visible to the victim only
        }

        mem.I32(client + (uint)GC.AfterSess(GL.gclient_t.damage_blood)) += damage;              // 0082a607
        uint damageFrom = client + (uint)GC.AfterSess(GL.gclient_t.damage_from);
        uint damageFromWorld = client + (uint)GC.AfterSess(GL.gclient_t.damage_fromWorld);
        if (dir != null)
        {
            mem.F32(damageFrom) = dirNormal[0];                                                 // 0082a61b
            mem.F32(damageFrom + 4) = dirNormal[1];
            mem.F32(damageFrom + 8) = dirNormal[2];
            mem.I32(damageFromWorld) = 0;
        }
        else
        {
            mem.F32(damageFrom) = mem.F32(targ + GE.r_currentOrigin);                          // 0082a657
            mem.F32(damageFrom + 4) = mem.F32(targ + GE.r_currentOrigin + 4);
            mem.F32(damageFrom + 8) = mem.F32(targ + GE.r_currentOrigin + 8);
            mem.I32(damageFromWorld) = 1;
        }
        float timePerPoint = DvarFloat("player_dmgtimer_timePerPoint");                         // 0082a692
        float maxTime = DvarFloat("player_dmgtimer_maxTime");                                   // 0082a6a2
        mem.I32(client + GL.playerState_s.damageTimer) += (int)((float)damage * timePerPoint);  // 0082a6ba
        if (dir != null)
        {
            float yaw = T6PmoveShared.VecToYaw(dir[1], dir[0]);                                 // 0082a6d6 005d9310 (vectoyaw)
            float view = mem.F32(client + GL.playerState_s.viewangles + 4);
            if (0.0f > view)
                view += 360.0f;
            float diff = yaw - (float)(int)view;
            if (0.0f > diff)
                diff += 360.0f;
            int direction;
            if (diff >= 315.0f || 45.0f > diff)
                direction = 2;
            else if (diff >= 135.0f && 225.0f > diff)
                direction = 1;
            else if (diff >= 45.0f && 135.0f > diff)
                direction = 4;
            else
                direction = 3;
            mem.I32(client + GL.playerState_s.dmgDirection) = direction;
        }
        else
            mem.I32(client + GL.playerState_s.dmgDirection) = 2;                                // 0082a780
        mem.I32(client + GL.playerState_s.dmgType) = DamageTypeOf(mod, weapon);                 // 0082a790..0082a8d9
        if ((float)mem.I32(client + GL.playerState_s.damageTimer) > maxTime)
            mem.I32(client + GL.playerState_s.damageTimer) = (int)maxTime;                      // 0082a8f5
        mem.I32(client + GL.playerState_s.damageDuration) = mem.I32(client + GL.playerState_s.damageTimer);
        mem.I32(targ + GE.health) -= damage;                                                    // 0082a919
        string weaponName = T6BgWeaponsAttach.GetWeaponName(WeaponDefs, weapon);                // 0082a92b 00458190
        G_DamageNotify(scr_const["damage"], targ, attacker, dir, point, damage, mod, dflags, 0, 0, weaponName, inflictor);   // 0082a95b 00463390

        if (mem.I32(targ + GE.health) > 0)
        {
            ApplyKnockBack(targ, damage, dirNormal, dflags, false);                             // 0082abf1
            uint pain = EntityPain(mem.U8(targ + GE.handler));
            if (pain != 0)
                CallPainHandler(pain, targ, attacker, damage, point, mod, dirNormal, hitLoc, weapon);   // 0082ac28
            mem.I32(client + GL.playerState_s.stats) = mem.I32(targ + GE.health);               // 0082ac33
            return;
        }

        // ---- the damage killed: last stand if the player may have one, else die ----
        // t6mp 0082a970..0082a9a6 / t6zm 008290b0..008290d3: the zombies build has no water test (the recovered server's
        // `(sSessionModeState & 0x10) != 0 || waterlevel == 0`).
        if (mem.I32(client + (uint)ClientLastStandOffset) == 0 && LastStandPossible(targ) &&
            ((SessionModeStateForPmove & 0x10) != 0 || mem.I32(client + GL.playerState_s.waterlevel) == 0))
        {
            uint pmFlags = mem.U32(client + GL.playerState_s.pm_flags);
            int lastStandEvent = (pmFlags & 2) != 0 ? AnimEtCrouchToLastStand : (pmFlags & 1) != 0 ? AnimEtProneToLastStand : AnimEtStandToLastStand;
            BG_AnimScriptEvent(client, lastStandEvent, 0, 1);                                   // 0082aa29 00453db0
            mem.I32(client + (uint)ClientLastStandOffset) = 1;
            mem.I32(client + GC.sess_cs + GL.clientState_s.lastStandStartTime) = level_time + 500;   // 0082aa55
            if ((mem.U32(client + GL.playerState_s.eFlags) & 0x300) != 0 ||
                mem.I32(client + GL.playerState_s.weaponstate) is 0x2c or 0x2d or 0x2e)
            {
                uint locked = T6GameMemory.Ent(mem.I16(client + GL.playerState_s.viewlocked_entNum));
                if (mem.U16(locked + GE.s_eType) == 0xb)
                    G_ClientStopUsingTurret(locked);                                            // 0082aa9f 006d0980 (GTurretPlayer.cs)
                mem.I32(client + GL.playerState_s.weaponstate) = 0;                             // 0082aab7
            }
            LastStandWeaponInterrupt(client);                                                   // 0082aabd 00824b30
            Scr_PlayerLastStand(targ, inflictor, attacker, damage, mod, weapon, dirNormal, hitLoc, psOffsetTime);   // 0082aae7 006ab480
        }
        if (mem.I32(targ + GE.health) > 0)
        {
            mem.I32(client + GL.playerState_s.stats) = mem.I32(targ + GE.health);
            return;
        }
        if (hitEvent != 0)
            mem.U8(hitEvent + (uint)(GL.gentity_t.s + GL.entityState_s.un1)) |= 2;              // 0082ab00
        int health = mem.I32(targ + GE.health);
        if (health < -999 || health >= 0)
            mem.I32(targ + GE.health) = -999;                                                   // 0082ab18
        ApplyKnockBack(targ, damage, dirNormal, dflags, true);                                  // 0082ab35
        if ((mem.U32(client + GL.playerState_s.eFlags) & 0x4000) != 0)
        {
            ushort ownerNum = mem.U16(targ + (uint)(GL.gentity_t.r + GL.entityShared_t.ownerNum));
            if (ownerNum != 0 && VEH_GetSeatPlayerOccupies(T6GameMemory.Ent(ownerNum - 1), targ) > 0)   // 0062b0f0 (GVehicleMethodsMisc.cs)
            {
                GscVm.Scr_AddInt(inst, 0);
                GscVm.Scr_NotifyNum(inst, mem.I32(targ + GE.s_number), 0, scr_const["vehicle_death"], 1);
            }
        }
        uint die = EntityDie(mem.U8(targ + GE.handler));
        if (die != 0)
        {
            PortOmitted(0x00b53c80, "die-handler profiler scope", "a SEH-wrapped marker with no game state");
            CallDieHandler(die, targ, inflictor, attacker, damage, mod, weapon, dirNormal, hitLoc, psOffsetTime);   // 0082abce
        }
        if (mem.U8(targ + GE.r_inuse) == 0)
            return;                                                                             // 0082abd3
        mem.I32(client + GL.playerState_s.stats) = mem.I32(targ + GE.health);                   // 0082ac33
    }

    // ===== LastStandPossible(self, weapon): t6mp 006f0e50, t6zm 0043b1d0 (recovered server 00583ae0) =====
    // Multiplayer: the second-chance perk (47, ps.perks[1] bit 15) or a viewmodel weapon carrying it (BG_HasPerk).
    // Zombies: count the active clients (state >= CS_ACTIVE among com_maxclients) and those not in last stand. A lone
    // active client that is still up may go down (solo: the script's Quick Revive decides between wait_and_revive and
    // game over); otherwise the up players are counted a second time onto the first count, so more than one up player
    // (that is, any up player at all in a co-op game) allows it: 0043b229..0043b25a.
    bool LastStandPossible(uint self)
    {
        if ((SessionModeStateForPmove & 0x10) == 0)
            return PlayerHasPerk(mem.U32(self + GE.client), 0x2f);                              // 006f0e5a..006f0e7b
        int maxClients = DvarInt("com_maxclients");                                             // 0043b1d0 0x25ba46c, 006a74c0
        int active = 0, up = 0;
        for (int i = 0; i < maxClients; ++i)
        {
            if (svs_clients[i].state < CS_ACTIVE)
                continue;                                                                       // 0043b1f4
            ++active;
            if (mem.I32(mem.U32(T6GameMemory.Ent(i) + GE.client) + (uint)ClientLastStandOffset) == 0)
                ++up;                                                                           // 0043b1f9..0043b20f (client +0x558c gentity)
        }
        if (active == 1 && up == 1)
            return true;                                                                        // 0043b21b..0043b228
        for (int i = 0; i < maxClients; ++i)
            if (svs_clients[i].state >= CS_ACTIVE &&
                mem.I32(mem.U32(T6GameMemory.Ent(i) + GE.client) + (uint)ClientLastStandOffset) == 0)
                ++up;                                                                           // 0043b230..0043b252
        return up > 1;                                                                          // 0043b254..0043b25a
    }

    /// <summary>ANIM_ET_LASTSTAND_TO_STAND / _TO_CROUCH / _TO_PRONE (scriptAnimEventTypes_t), the revive transitions.</summary>
    const int AnimEtLastStandToStand = 0x1f, AnimEtLastStandToCrouch = 0x20, AnimEtLastStandToProne = 0x21;

    // ===== reviveplayer(): t6mp 0082ac50, t6zm 00829380 (recovered server 00583720 PlayerCmd_RevivePlayer) =====
    // Ends last stand: the damage blend, the damage-from-world flag and the revive flag clear; the stance the player's last
    // command asks for (a copy of g_pmove[clientNum] (pmove_t copy 006ec710): cmd.button_bits[0] bit 22 crouch, bit 23
    // prone) picks the get-up animation event, run with a local holdrand seeded from level.time and stepped four times
    // (00829434..0082943d, 0061cef0); then last stand and its timers clear, the last-stand weapon is none and the player
    // is back at sess.maxHealth (health, maxHealth and ps.stats[0]) with no damage blood.
    void PlayerCmd_RevivePlayer(scr_entref_t entref)
    {
        uint ent = PlayerOfEntref(entref);                                                      // 00829386..008293da
        uint client = mem.U32(ent + GE.client);
        mem.I32(client + GL.playerState_s.damageTimer) = 0;                                     // 008293e2
        mem.I32(client + GL.playerState_s.damageDuration) = 0;                                  // 008293ee
        int clientNum = mem.I32(client + GL.playerState_s.clientNum);
        uint buttons = g_pmove[clientNum].Cmd.ButtonBits0;                                      // 0082940c 006ec710 (the copy), 00829442
        mem.I32(client + (uint)GC.AfterSess(GL.gclient_t.damage_fromWorld)) = 0;                // 0082941c (+0x56c4)
        mem.I32(client + (uint)GC.AfterSess(GL.gclient_t.revive)) = 0;                          // 00829428 (+0x57e0)
        uint holdrand = (uint)level_time;                                                       // 0082942e
        for (int i = 0; i < 4; ++i)
            holdrand = holdrand * 0x343fd + 0x269ec3;                                           // 0061cef0
        int scriptEvent = (buttons & T6ButtonBits.Crouch) != 0 ? AnimEtLastStandToCrouch
            : (buttons & T6ButtonBits.Prone) != 0 ? AnimEtLastStandToProne : AnimEtLastStandToStand;   // 00829450..0082946a
        BG_AnimScriptEvent(client, scriptEvent, 0, 1, ref holdrand);                            // 00829485 00614300
        mem.I32(client + (uint)ClientLastStandOffset) = 0;                                      // 00829490 (+0x57f0)
        mem.I32(client + (uint)GC.AfterSess(GL.gclient_t.lastStandTime)) = 0;                   // 0082949c (+0x57f4)
        mem.U32(client + GL.playerState_s.lastStandPrevWeapon) = 0;                             // 008294a8
        uint levelClient = T6GameMemory.Client(mem.I32(ent + GE.s_number));                     // 008294b4 / 008294bf 006ac570
        mem.I32(levelClient + GC.sess_cs + GL.clientState_s.lastStandStartTime) = 0;           // 008294b9
        mem.I32(levelClient + GC.sess_cs + GL.clientState_s.beingRevived) = 0;                 // 008294c4
        mem.I32(ent + GE.health) = mem.I32(client + GC.sess_maxHealth);                         // 008294d3
        mem.I32(ent + GE.maxHealth) = mem.I32(client + GC.sess_maxHealth);                      // 008294df
        mem.I32(client + (uint)GC.AfterSess(GL.gclient_t.damage_blood)) = 0;                    // 008294e5 (+0x56b4)
        mem.I32(client + GL.playerState_s.stats) = mem.I32(ent + GE.health);                    // 008294fb
    }

    // ===== undolaststand(): t6mp 00825180, t6zm 00823aa0 (recovered server 00583930 PlayerCmd_UndoLastStand) =====
    // The revive flag, last stand and its time, and the client state's last-stand start and being-revived clear.
    void PlayerCmd_UndoLastStand(scr_entref_t entref)
    {
        uint ent = PlayerOfEntref(entref);
        uint client = mem.U32(ent + GE.client);
        mem.I32(client + (uint)GC.AfterSess(GL.gclient_t.revive)) = 0;                          // 00823af7
        mem.I32(client + (uint)ClientLastStandOffset) = 0;                                      // 00823b03
        mem.I32(client + (uint)GC.AfterSess(GL.gclient_t.lastStandTime)) = 0;                   // 00823b0f
        uint levelClient = T6GameMemory.Client(mem.I32(ent + GE.s_number));                     // 00823b18 / 00823b23 006ac570
        mem.I32(levelClient + GC.sess_cs + GL.clientState_s.lastStandStartTime) = 0;           // 00823b1d
        mem.I32(levelClient + GC.sess_cs + GL.clientState_s.beingRevived) = 0;                 // 00823b2b
    }

    // ===== setlaststandprevweap(name): t6mp 00829920, t6zm 00828060 (recovered server 0058aba0) =====
    // ps.lastStandPrevWeapon = G_GetWeaponForFullName(Scr_GetString(0)) (t6mp 0054e990 -> 006f80f0, t6zm 0050b160 -> 005dda90).
    void PlayerCmd_SetLastStandPrevWeap(scr_entref_t entref)
    {
        uint ent = PlayerOfEntref(entref);
        uint weapon = G_GetWeaponForFullName(ParamString(0));                                   // 008280b4 / 008280ba
        mem.U32(mem.U32(ent + GE.client) + GL.playerState_s.lastStandPrevWeapon) = weapon;      // 008280c8
    }

    /// <summary>The damage type shown to the cgame (ps.dmgType) for a means of death and weapon (0082a790..0082a8d9).</summary>
    int DamageTypeOf(int mod, uint weapon)
    {
        switch (mod)
        {
            case Mod.Burned:
                return 2;
            case Mod.Grenade or Mod.GrenadeSplash or Mod.Projectile or Mod.ProjectileSplash or Mod.Explosive:
                return 5;
            case Mod.Melee or Mod.Bayonet:
                return !IsWeaponNone(weapon) && WeaponDefs.Def(weapon).weapType == T6WeapType.WEAPTYPE_RIOTSHIELD ? 7 : 3;
            case Mod.HeadShot:
                return 4;
            case Mod.Suicide:
                return 6;
            case Mod.Falling:
                return 8;
            default:
            {
                if (IsWeaponNone(weapon))
                    return 0;
                int weapClass = WeaponDefs.Def(weapon).weapClass;
                return weapClass is T6WeapClass.WEAPCLASS_SPREAD or T6WeapClass.WEAPCLASS_PISTOL_SPREAD ? 1 : 0;
            }
        }
    }

    // ===== t6mp 00824b30 (server 00582370): ForceGrenadeThrow(ps) =====
    // A grenade being prepared, held or cooked (weaponstate 0x16 / 0x17 / 0x1a) is forced to throw (state 0x18) when last stand begins.
    void LastStandWeaponInterrupt(uint client)
    {
        int weaponstate = mem.I32(client + GL.playerState_s.weaponstate);
        if (weaponstate is not (0x16 or 0x17 or 0x1a))
            return;                                                                             // 00824b48..00824b55
        uint offHand = mem.U32(client + GL.playerState_s.offHandWeapon);                        // 00824b38
        T6WeaponDef def = WeaponDefs.Def(offHand);                                              // 005846f0
        mem.I32(client + GL.playerState_s.weaponstate) = 0x18;                                  // 00824b5e
        mem.I32(client + GL.playerState_s.weaponTime) = T6BgWeapons.GetFireTime(WeaponDefs, offHand);   // 00824b68 005d24b0
        mem.U32(client + GL.playerState_s.weapFlags) |= 2;                                      // 00824b7b
        mem.I32(client + GL.playerState_s.weaponDelay) = def.iFireDelay;                        // 00824b82
        if (mem.I32(client + GL.playerState_s.pm_type) < 10)
            mem.I32(client + GL.playerState_s.weapAnim) = (~mem.I32(client + GL.playerState_s.weapAnim) & 0x400) | 2;   // 00824b88 0043d170
    }

    // ===== t6mp 006ab480: Scr_PlayerLastStand(self, inflictor, attacker, damage, mod, weapon, dir, hitLoc, psOffsetTime) =====
    // Nine arguments for CodeCallback_PlayerLastStand(inflictor, attacker, damage, mod, weapon, dir, hitLoc, timeOffset, 0).
    void Scr_PlayerLastStand(uint self, uint inflictor, uint attacker, int damage, int mod, uint weapon, float[]? dir, int hitLoc, int psOffsetTime)
    {
        GscVm.Scr_AddInt(inst, 0);                                                              // 006ab48a
        GscVm.Scr_AddInt(inst, psOffsetTime);                                                   // 006ab499
        GscVm.Scr_AddConstString(inst, hitLocConstNames_[hitLoc]);                              // 006ab4a6 0057aa50
        AddVectorOrUndefined(dir);                                                              // 006ab4c0
        AddString(T6BgWeaponsAttach.GetWeaponName(WeaponDefs, weapon));                         // 006ab4ed 00458190
        AddMeansOfDeath(mod);                                                                   // 006ab504
        GscVm.Scr_AddInt(inst, damage);
        AddEntityOrUndefined(attacker);
        AddEntityOrUndefined(inflictor);
        Scripts.ExecEntThreadAndFree(this, mem.I32(self + GE.s_number), g_scr_data.gametype_playerlaststand, 9);   // 00453080
    }
}
