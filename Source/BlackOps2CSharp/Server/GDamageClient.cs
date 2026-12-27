using T6.Content.Gsc;

namespace T6.Game;

// ============================================================================
// Damage to a player: G_DamageClient (t6mp 00663d10) and the gametype callbacks it starts (Scr_PlayerDamage 005a44b0 ->
// CodeCallback_PlayerDamage, Scr_PlayerKilled 00642500 -> CodeCallback_PlayerKilled, Scr_PlayerLastStand 006ab520 ->
// CodeCallback_PlayerLastStand). The script callback decides the outcome and calls the player's finishPlayerDamage
// (GFinishPlayerDamage.cs). The retail t6mp build has no remote-revive branch (the dedicated-server reference has one).
// ============================================================================

internal sealed partial class T6ServerGame
{
    const int PmTypeDead = 10;                                                                  // PM_DEAD: damage is ignored
    const uint OtherFlagsNoDamage = 1;                                                          // ps.otherFlags bit 0
    static int ClientLastStandOffset => GC.AfterSess(GL.gclient_t.lastStand);                  // t6mp 0x57f0
    const int ConnectedState = 2;                                                               // CON_CONNECTED

    // ===== t6mp 00663d10: G_DamageClient(targ, inflictor, attacker, dir, point, damage, dflags, mod, weapon, hitLoc, timeOffset, boneIndex) =====
    // Nothing happens for a target that takes no damage, damage below 1, a shield hit, a client that is not connected, a dead
    // movement type, or one with otherFlags bit 0. An unset weapon (0xff) is the inflictor's, else the attacker's, else none.
    // A client in last stand ignores damage until its last-stand start time passes (melee excepted). The damage is scaled by
    // the weapon's hit-location multiplier (not for melee, MOD_MELEE 7) and is at least 1; an online recorded game logs the
    // hit; then the gametype's player damage callback runs, the spawn system registers the damage and a lagged-damage check
    // (online only) follows.
    internal void G_DamageClient(uint targ, uint inflictor, uint attacker, float[]? dir, float[]? point, int damage, int dflags, int mod,
        uint weapon, int hitLoc, int timeOffset, ushort boneIndex)
    {
        if (mem.U8(targ + GE.takedamage) == 0 || damage <= 0 || hitLoc == HitLocShield)
            return;                                                                             // 00663d15..00663d32
        uint client = mem.U32(targ + GE.client);
        if (mem.I32(client + GC.sess_connected) != ConnectedState)
            return;                                                                             // 00663d3e
        if (mem.I32(client + GL.playerState_s.pm_type) == PmTypeDead)
            return;                                                                             // 00663d4b
        if ((mem.U32(client + GL.playerState_s.otherFlags) & OtherFlagsNoDamage) != 0)
            return;                                                                             // 00663d55
        if ((weapon & 0xff) == 0xff)
        {
            if (inflictor != 0)
                weapon = G_GetWeaponForEntity(inflictor);                                       // 00663d75 00609c90
            else if (attacker != 0)
                weapon = G_GetWeaponForEntity(attacker);                                        // 00663d88
            else
                weapon = 0;                                                                     // 00663d96
        }
        bool applyMultiplier = true;
        if (mem.I32(client + (uint)ClientLastStandOffset) != 0)                                 // 00663da4
        {
            if (mod == Mod.Melee)
                applyMultiplier = false;                                                        // 00663db2
            else
            {
                int lastStandStart = mem.I32(client + GC.sess_cs + GL.clientState_s.lastStandStartTime);   // 00663dbf 00642860
                if (lastStandStart > level_time)
                    return;                                                                     // 00663dcb
            }
        }
        if (applyMultiplier && mod != Mod.Melee)
        {
            float multiplier = G_GetWeaponHitLocationMultiplier(hitLoc, weapon);                // 00663de0 00472780
            damage = (int)((double)multiplier * damage);                                        // 00663de5 fimul, 00663dec ftol
        }
        if (damage <= 0)
            damage = 1;                                                                         // 00663dfa
        if (MatchRecorderRunning() && attacker != 0)
            MatchRecorderEntry(0x0042ceb0, "MatchRecordHit");                                   // 00663e04..00663e30
        ProfileCombatDamage();                                                                  // opt-in combat benchmark only
        Scr_PlayerDamage(targ, inflictor, attacker, damage, dflags, mod, weapon, point, dir, hitLoc, timeOffset, boneIndex);   // 00663e64 005a44b0
        SpawnSystem_RegisterPlayerDamage(targ, inflictor, weapon);                              // 00663e70 004cc900
        G_DetectLaggedDamage(targ, inflictor);                                                  // 00663e78 0082b100
    }

    // ===== t6mp 0082b100: G_DetectLaggedDamage(targ, inflictor) (server 0058ef10) =====
    // Online games only: a loopback host damaging a remote client over the lag threshold is reported. Offline nothing.
    void G_DetectLaggedDamage(uint targ, uint inflictor)
    {
        if (!Com_SessionMode_IsOnlineGame())
            return;                                                                             // 0082b103 0043e970
        if (mem.U32(targ + GE.client) != 0 && inflictor != 0 && mem.U32(inflictor + GE.client) != 0)
            OnlineGap(0x0082b11e, "G_DetectLaggedDamage: an online game's lag detection (svs.clients netchan address types) is not ported");
    }

    // ===== t6mp 005a44b0: Scr_PlayerDamage(self, inflictor, attacker, damage, dflags, mod, weapon, point, dir, hitLoc, timeOffset, boneIndex) =====
    // Eleven arguments for CodeCallback_PlayerDamage(inflictor, attacker, damage, flags, mod, weapon, point, dir, hitLoc,
    // timeOffset, boneIndex) in reverse (the VM pops from the top): boneIndex first. A missing direction / point / attacker /
    // inflictor is undefined; a means of death outside the table is the string "badMOD".
    void Scr_PlayerDamage(uint self, uint inflictor, uint attacker, int damage, int dflags, int mod, uint weapon, float[]? point,
        float[]? dir, int hitLoc, int timeOffset, ushort boneIndex)
    {
        GscVm.Scr_AddInt(inst, boneIndex);                                                      // 005a44be
        GscVm.Scr_AddInt(inst, timeOffset);                                                     // 005a44cd
        GscVm.Scr_AddConstString(inst, hitLocConstNames_[hitLoc]);                              // 005a44da 0057aa50
        AddVectorOrUndefined(dir);                                                              // 005a44f4
        AddVectorOrUndefined(point);                                                            // 005a4516
        AddString(T6BgWeaponsAttach.GetWeaponName(WeaponDefs, weapon));                         // 005a4543 00458190
        AddMeansOfDeath(mod);                                                                   // 005a455a
        GscVm.Scr_AddInt(inst, dflags);                                                         // 005a458c
        GscVm.Scr_AddInt(inst, damage);
        AddEntityOrUndefined(attacker);                                                         // 005a45aa
        AddEntityOrUndefined(inflictor);                                                        // 005a45c5
        Scripts.ExecEntThreadAndFree(this, mem.I32(self + GE.s_number), g_scr_data.gametype_playerdamage, 0xb);   // 005a45f8 00453080
    }

    // ===== t6mp 00642500: Scr_PlayerKilled(self, inflictor, attacker, damage, mod, weapon, dir, hitLoc, psTimeOffset, deathAnimDuration) =====
    // Nine arguments for CodeCallback_PlayerKilled(inflictor, attacker, damage, mod, weapon, dir, hitLoc, timeOffset,
    // deathAnimDuration).
    internal void Scr_PlayerKilled(uint self, uint inflictor, uint attacker, int damage, int mod, uint weapon, float[]? dir, int hitLoc,
        int psTimeOffset, int deathAnimDuration)
    {
        GscVm.Scr_AddInt(inst, deathAnimDuration);                                              // 0064250d
        GscVm.Scr_AddInt(inst, psTimeOffset);                                                   // 0064251c
        GscVm.Scr_AddConstString(inst, hitLocConstNames_[hitLoc]);                              // 00642529 0057aa50
        AddVectorOrUndefined(dir);                                                              // 00642543
        AddString(T6BgWeaponsAttach.GetWeaponName(WeaponDefs, weapon));                         // 00642570 00458190
        AddMeansOfDeath(mod);                                                                   // 00642587
        GscVm.Scr_AddInt(inst, damage);                                                         // 006425b9
        AddEntityOrUndefined(attacker);                                                         // 006425c8
        AddEntityOrUndefined(inflictor);
        Scripts.ExecEntThreadAndFree(this, mem.I32(self + GE.s_number), g_scr_data.gametype_playerkilled, 9);   // 00642615 00453080
    }

    void AddVectorOrUndefined(float[]? v)
    {
        if (v == null)
            GscVm.Scr_AddUndefined(inst);                                                       // 004099d0
        else
            GscVm.Scr_AddVector(inst, v);                                                       // 0052c450
    }

    void AddEntityOrUndefined(uint ent)
    {
        if (ent == 0)
            GscVm.Scr_AddUndefined(inst);
        else
            Scr_AddEntity(ent);                                                                 // 006a4790
    }

    /// <summary>A means of death below 0x15 is its script constant, anything else the string "badMOD" (005a455a / 00642587).</summary>
    void AddMeansOfDeath(int mod)
    {
        if ((uint)mod < Mod.Num)
            GscVm.Scr_AddConstString(inst, ModConst(mod));                                      // 0066b740
        else
            AddString("badMOD");                                                                // 0048f350
    }
}
