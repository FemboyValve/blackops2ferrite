using T6.Content.Gsc;
using TI = T6.Game.GL.TurretInfo;

namespace T6.Game;

// ============================================================================
// Turret entities (Docs/T6VehiclePort.md, group 2): turretInfoStore, G_SpawnTurret, spawnturret, SP_turret (misc_turret),
// G_FreeTurret and the two think handlers. Transcribed from the t6mp bodies; the dedicated server's Misc\turret.cpp names
// them. The targeting (GTurretTargeting.cs), firing / heat / sound and the script methods (GTurretFire.cs,
// GTurretMethods.cs) and the player's use of a turret (GTurretPlayer.cs) are the neighbouring files.
//
// TurretInfo is the server header's layout (GL.TurretInfo, 0x11c bytes); t6mp's is the same: the store's stride
// (0053f054 add eax, 0x470 = 4 * 0x11c), the memset (0053f085 push 0x11c) and every member the bodies touch.
// ============================================================================

internal sealed partial class T6ServerGame
{
    /// <summary>turretInfoStore[32] (t6mp 024e5b38 .. 024e7eb8; 004dfb40).</summary>
    public const uint TurretInfoStoreAddress = 0x024e5b38;

    /// <summary>MAX_TURRETS (t6mp 0053f070: cmp ecx, 0x20).</summary>
    public const int MaxTurrets = 0x20;

    /// <summary>ET_TURRET (t6mp 0053f71e: mov eax, 0xb).</summary>
    const int ET_TURRET = 0xb;

    /// <summary>The static entity range of turrets: 0x20 slots from entity 0x4e (t6mp 004a54f0).</summary>
    const int TurretEntityFirst = 0x4e, TurretEntityCount = 0x20;

    /// <summary>entityHandlers 0x11 (a turret's first think, 00677b70) and 0x12 (turret_think 0064f550).</summary>
    const int TurretInitHandler = 0x11, TurretHandler = 0x12;

    /// <summary>WEAPCLASS_TURRET (t6mp 0053f111: cmp dword ptr [ebp + 0x20], 7).</summary>
    const int WEAPCLASS_TURRET = 7;

    // TurretInfo.flags bits the bodies name.
    const int TURRET_FLAG_AI = 1, TURRET_FLAG_AUTO = 2, TURRET_FLAG_PLAYER_USED = 0x800, TURRET_FLAG_USABLE = 0x1000;
    /// <summary>The turret types of setturrettype: 0x40000 the killstreak ("tow") turret, 0x400000 the sentry.</summary>
    const int TURRET_FLAG_TOW = 0x40000, TURRET_FLAG_SENTRY = 0x400000;

    /// <summary>1 / 360 (t6mp 00c673e8, 0x3b360b61): the angle normalisations' scale.</summary>
    const float TurretInv360 = 0.0027777778f;

    bool turretStoreMapped_;

    static uint TurretInfoAt(int index) => TurretInfoStoreAddress + (uint)(index * TI.Size);

    /// <summary>self->pTurretInfo (gentity_t +0x160).</summary>
    uint TurretInfoOf(uint ent) => mem.U32(ent + (uint)GL.gentity_t.pTurretInfo);

    // ===== t6mp 004dfb40: the turret store reset of G_InitGame =====
    // Every slot's inuse cleared; level.turrets (02366bb8) = turretInfoStore.
    void G_InitTurrets()
    {
        if (!turretStoreMapped_)
        {
            mem.MapGlobal(TurretInfoStoreAddress, MaxTurrets * TI.Size, "turretInfoStore (TurretInfo[32])");
            turretStoreMapped_ = true;
        }
        for (int i = 0; i < MaxTurrets; ++i)
            mem.U8(TurretInfoAt(i) + TI.inuse) = 0;
        LevelU32(GL.level_locals_t.turrets) = TurretInfoStoreAddress;
    }

    /// <summary>Test seam: the hud rig does not run G_InitGame, a suite that spawns turrets maps the store itself.</summary>
    internal void TestInitTurrets()
    {
        if (!turretStoreMapped_)
            G_InitTurrets();
    }

    // ===== t6mp 0085d770: G_SpawnStaticEntity(first in ecx, count in edx, name) (server 006029a0) =====
    // The first entity of [first, first + count) that is not in use; none is Com_Error(ERR_DROP,
    // "G_SpawnStaticEntity: no free %s entities\n"). Then G_InitGentity's stores (inlined: 0085d7c2..0085d841).
    uint G_SpawnStaticEntity(int first, int count, string name)
    {
        for (int i = first; i < first + count; ++i)
        {
            uint ent = T6GameMemory.Ent(i);
            if (mem.U8(ent + GE.r_inuse) != 0)
                continue;
            G_InitGentity(ent);
            return ent;
        }
        throw Com_Error(1, $"G_SpawnStaticEntity: no free {name} entities\n");
    }

    // ===== t6mp 0049f2c0: G_SpawnFloat(spawnVar, key, default, out) =====
    // G_SpawnString (004746d0) and atof (00a749b5) of the value; the result says whether the key was there.
    bool G_SpawnFloat(string key, string defaultString, out float value)
    {
        bool found = G_SpawnString(key, defaultString, out string? text);
        value = (float)Atof(text ?? "");
        return found;
    }

    // ===== t6mp 0053f010: G_SpawnTurret(self, weaponinfoname, spawnVar) (server 006407d0) =====
    // spawnVars: SP_turret passes the level's spawn vars, spawnturret NULL (every "spawn var or the WeaponDef's" read then
    // takes the WeaponDef's).
    void G_SpawnTurret(uint self, string weaponinfoname, bool spawnVars)
    {
        int index = 0;
        while (index < MaxTurrets && mem.U8(TurretInfoAt(index) + TI.inuse) != 0)
            ++index;
        if (index == MaxTurrets)
            throw Com_Error(1, $"G_SpawnTurret: max number of turrets ({MaxTurrets}) exceeded");   // 0053f075
        uint info = TurretInfoAt(index);
        mem.Clear(info, TI.Size);                                                              // 0053f08c
        mem.U32(self + (uint)GL.gentity_t.pTurretInfo) = info;
        mem.U8(info + TI.inuse) = 1;
        mem.F32(info + TI.scanningPitch) = 0.0f;
        mem.I32(info + TI.turretRotateState) = 0;
        mem.I32(info + TI.sndIsFiring) = 0;

        // 0053f0b7: BG_GetWeaponForFullName(name, G_GetWeaponForName_Internal); no weapon (0, or weapon index 0):
        // BG_GetWeaponForName(name, G_RegisterWeapon) (004b4270); still none: ERR_DROP.
        uint weapon = G_GetWeaponForFullName(weaponinfoname);
        mem.U32(self + GL.gentity_t.s + GL.entityState_s.weapon) = weapon;
        mem.U8(self + GL.gentity_t.s + GL.entityState_s.weaponModel) = 0;
        if (weapon == 0 || (weapon & 0xff) == 0)
        {
            weapon = WeaponRegistry.BG_GetWeaponForName(B(weaponinfoname), G_RegisterWeapon);
            mem.U32(self + GL.gentity_t.s + GL.entityState_s.weapon) = weapon;
            if (weapon == 0 || (weapon & 0xff) == 0)
                throw Com_Error(1, $"bad weaponinfo '{weaponinfoname}' specified for turret");      // 0053f0f0
        }
        T6WeaponDef weapDef = WeaponDefs.Def(weapon);                                           // 0053f107 005846f0
        if (weapDef.weapClass != WEAPCLASS_TURRET)
            GscVm.Scr_Error(inst, $"Could not load turret '{weaponinfoname}'", false);          // 0053f11b
        if (level_initializing == 0 && itemRegistered_[weapon & 0xff] == 0)
            GscVm.Scr_Error(inst, $"turret '{weaponinfoname}' not precached", false);           // 0053f158

        mem.I32(info + TI.fireTime) = 0;
        mem.I32(info + TI.stance) = weapDef.stance;
        mem.I32(info + TI.prevStance) = -1;
        mem.I32(info + TI.fireSndDelay) = 0;
        mem.F32(info + TI.heatVal) = 0.0f;
        mem.U8(info + TI.overheating) = 0;
        // The sound aliases (SND_HashName 00651f20). The two "loop end" aliases are gated on the stop sounds being named
        // but hash the loop-end sounds (0053f228: cmp [weapDef + 0xcc], 0 / mov eax, [weapDef + 0xc0]), as in retail.
        mem.U32(info + TI.fireSnd) = TurretSoundHash(weapDef.fireLoopSound);
        mem.U32(info + TI.fireSndPlayer) = TurretSoundHash(weapDef.fireLoopSoundPlayer);
        mem.U32(info + TI.startFireSnd) = TurretSoundHash(weapDef.fireStartSound);
        mem.U32(info + TI.startFireSndPlayer) = TurretSoundHash(weapDef.fireStartSoundPlayer);
        mem.U32(info + TI.loopFireEnd) = weapDef.fireStopSound == null ? 0 : T6SndHash.SND_HashName(B(weapDef.fireLoopEndSound ?? ""));
        mem.U32(info + TI.loopFireEndPlayer) = weapDef.fireStopSoundPlayer == null ? 0 : T6SndHash.SND_HashName(B(weapDef.fireLoopEndSoundPlayer ?? ""));
        mem.U32(info + TI.rotateLoopSnd) = TurretSoundHash(weapDef.rotateLoopSound);
        mem.U32(info + TI.rotateLoopSndPlayer) = TurretSoundHash(weapDef.rotateLoopSoundPlayer);
        mem.U32(info + TI.rotateStopSnd) = TurretSoundHash(weapDef.rotateStopSound);
        mem.U32(info + TI.rotateStopSndPlayer) = TurretSoundHash(weapDef.rotateStopSoundPlayer);

        // arcmin[1] = -rightarc, never positive (0053f342).
        float value;
        if (!spawnVars || !G_SpawnFloat("rightarc", "", out value))
            value = weapDef.rightArc;
        value *= -1.0f;
        if (value > 0.0f)
            value = 0.0f;
        mem.F32(info + TI.arcmin + 4) = value;
        mem.F32(info + TI.initialYawmin) = value;
        // arcmax[1] = leftarc, never negative (0053f391).
        if (!spawnVars || !G_SpawnFloat("leftarc", "", out value))
            value = weapDef.leftArc;
        if (0.0f > value)
            value = 0.0f;
        mem.F32(info + TI.arcmax + 4) = value;
        mem.F32(info + TI.initialYawmax) = value;
        // forwardAngleDot = cos(clamp(yawmax - yawmin, 90, 180) degrees) (0053f3ae..0053f3f0; the clamp's two tests are
        // retail's: a span of 180 or more is 180, one of 90 or less is 90).
        float span = value - mem.F32(info + TI.initialYawmin);
        mem.F32(info + TI.forwardAngleDot) = span;
        float clamped = span - 180.0f >= 0.0f ? 180.0f : span;
        if (90.0f - span >= 0.0f)
            clamped = 90.0f;
        mem.F32(info + TI.forwardAngleDot) = SpawnLibm.cosf(clamped * 0.017453292f);    // 0053f3eb 00a74613
        // arcmin[0] = -toparc, never positive; arcmax[0] = bottomarc, never negative.
        if (!spawnVars || !G_SpawnFloat("toparc", "", out value))
            value = weapDef.topArc;
        value *= -1.0f;
        if (value > 0.0f)
            value = 0.0f;
        mem.F32(info + TI.arcmin) = value;
        if (!spawnVars || !G_SpawnFloat("bottomarc", "", out value))
            value = weapDef.bottomArc;
        if (0.0f > value)
            value = 0.0f;
        mem.F32(info + TI.arcmax) = value;
        // convergenceTime[1] (yaw): "yawconvergencetime", else "convergencetime", else the WeaponDef's; seconds to ms.
        if (!spawnVars || (!G_SpawnFloat("yawconvergencetime", "", out value) && !G_SpawnFloat("convergencetime", "", out value)))
            value = weapDef.yawConvergenceTime;
        mem.I32(info + TI.convergenceTime + 4) = TurretSecondsToMs(value);
        if (!spawnVars || !G_SpawnFloat("pitchconvergencetime", "", out value))
            value = weapDef.pitchConvergenceTime;
        mem.I32(info + TI.convergenceTime) = TurretSecondsToMs(value);
        if (!spawnVars || !G_SpawnFloat("suppressionTime", "", out value))
            value = weapDef.suppressTime;
        mem.I32(info + TI.suppressTime) = TurretSecondsToMs(value);
        // maxRangeSquared: a positive range squared, else FLT_MAX (0053f5f5).
        if (!spawnVars || !G_SpawnFloat("maxrange", "", out value))
            value = weapDef.maxRange;
        mem.F32(info + TI.maxRangeSquared) = value > 0.0f ? value * value : float.MaxValue;
        mem.F32(info + TI.dropPitch) = -90.0f;
        if (mem.I32(self + GE.health) == 0)
            mem.I32(self + GE.health) = 100;
        // accuracy: outside [0, 1] is 0 when negative, 1 when above (0053f65f).
        if (!spawnVars || !G_SpawnFloat("accuracy", "1", out value))
            value = weapDef.accuracy;
        if (0.0f > value)
            value = 0.0f;
        else if (value > 1.0f)
            value = 1.0f;
        mem.F32(info + TI.accuracy) = value;
        if (!spawnVars || !G_SpawnFloat("aiSpread", "1", out value))
            value = weapDef.aiSpread;
        if (0.0f > value)
            value = 0.0f;
        mem.F32(info + TI.aiSpread) = value;
        if (!spawnVars || !G_SpawnFloat("playerSpread", "1", out value))
            value = weapDef.playerSpread;
        if (0.0f > value)
            value = 0.0f;
        mem.F32(info + TI.playerSpread) = value;

        mem.I32(info + TI.flags) = TURRET_FLAG_USABLE | TURRET_FLAG_AUTO | TURRET_FLAG_AI;       // 0053f6fc: 0x1003
        mem.I32(info + TI.state) = 0;
        mem.I32(info + TI.prevSentTarget) = -1;
        mem.I32(self + GE.flags) |= 0x1000;
        mem.I32(self + GE.clipmask) = 1;
        mem.I32(self + GE.r_contents) = 0x200004;
        mem.U8(self + GE.r_svFlags) = 0;
        mem.I16(self + GE.s_eType) = ET_TURRET;
        G_DObjUpdate(self);                                                                     // 0053f746 004bd5e0
        mem.F32(self + GE.r_mins) = -32.0f;
        mem.F32(self + GE.r_mins + 4) = -32.0f;
        mem.F32(self + GE.r_mins + 8) = 0.0f;
        mem.F32(self + GE.r_maxs) = 32.0f;
        mem.F32(self + GE.r_maxs + 4) = 32.0f;
        mem.F32(self + GE.r_maxs + 8) = 56.0f;
        G_SetOrigin(self, ReadVec(self + GE.r_currentOrigin));                                  // 0053f79e 006c4420
        G_SetAngle(self, ReadVec(self + GE.r_currentAngles));                                   // 0053f7ab 00429a30
        // s.lerp.u.turret.gunAngles = 0 (+0x54).
        mem.F32(self + TurretGunAngles) = 0.0f;
        mem.F32(self + TurretGunAngles + 4) = 0.0f;
        mem.F32(self + TurretGunAngles + 8) = 0.0f;
        mem.U8(self + GE.handler) = TurretInitHandler;
        mem.I32(self + GE.nextthink) = level_time + 50;
        mem.U8(self + GE.s_apos + (uint)GL.trajectory_t.trType) = 4;                            // 0053f7d8
        mem.U8(self + GE.takedamage) = 0;
        SV_LinkEntity(self);                                                                    // 0053f7e3 004090a0
    }

    /// <summary>s.lerp.u.turret (entityState +0x54): gunAngles, ownerNum, heatVal, overheating, pivotOffset, flags.</summary>
    const uint TurretLerp = (uint)(GE.s_lerp + GL.LerpEntityState.u);
    const uint TurretGunAngles = TurretLerp + GL.LerpEntityStateTurret.gunAngles;
    const uint TurretLerpFlags = TurretLerp + GL.LerpEntityStateTurret.flags;

    static uint TurretSoundHash(string? name) => name == null ? 0 : T6SndHash.SND_HashName(B(name));

    /// <summary>(int)(max(seconds, 0) * 1000 + 0.5) (t6mp 0053f4cf..0053f4f0, cvttss2si).</summary>
    static int TurretSecondsToMs(float seconds)
    {
        if (0.0f > seconds)
            seconds = 0.0f;
        return (int)(seconds * 1000.0f + 0.5f);
    }

    // ===== t6mp 00848740: GScr_SpawnTurret(classname, origin, weaponinfo) (server 005ceea0) =====
    // A static turret entity (004a54f0: G_SpawnStaticEntity(0x4e, 0x20, "turret")), the classname (a const string, +0x176),
    // the origin, G_SpawnTurret without spawn vars, takedamage 1, svFlags 4, SV_LinkEntity; the entity is pushed.
    void GScr_SpawnTurret()
    {
        ushort classname = (ushort)GscVm.Scr_GetConstString(inst, 0);
        Span<float> origin = stackalloc float[3];
        GscVm.Scr_GetVector(inst, 1, origin);
        string weaponinfo = ParamString(2);
        uint ent = G_SpawnStaticEntity(TurretEntityFirst, TurretEntityCount, "turret");
        sl.Scr_SetString(ref mem.U16(ent + GE.classname), classname);
        mem.F32(ent + GE.r_currentOrigin) = origin[0];
        mem.F32(ent + GE.r_currentOrigin + 4) = origin[1];
        mem.F32(ent + GE.r_currentOrigin + 8) = origin[2];
        G_SpawnTurret(ent, weaponinfo, false);
        mem.U8(ent + GE.takedamage) = 1;
        mem.U8(ent + GE.r_svFlags) = 4;
        SV_LinkEntity(ent);
        Scr_AddEntity(ent);
    }

    // ===== t6mp 006d07b0: SP_turret(self, spawnVar) (the "misc_turret" spawn function; server 006411a0) =====
    void SP_turret(uint self)
    {
        if (!G_SpawnString("weaponinfo", "", out string? weaponinfo))
            throw Com_Error(1, "no weaponinfo specified for turret");
        G_SpawnTurret(self, weaponinfo!, true);
    }

    // ===== t6mp 00573b10: G_FreeTurret(self) (server 0063f9f0; G_FreeEntity 0069a721) =====
    // A turret a client owns is left first (G_ClientStopUsingTurret 006d0980); an active turret notifies
    // "turret_deactivate" while the script system runs; the three handles are released and the slot freed.
    void G_FreeTurret(uint self)
    {
        uint info = TurretInfoOf(self);
        ushort ownerNum = mem.U16(self + GE.r_ownerNum);
        uint owner = T6GameMemory.Ent(ownerNum == 0 ? 0x3ff : ownerNum - 1);
        if (mem.U32(owner + GE.client) != 0)
            G_ClientStopUsingTurret(self);
        if (mem.U8(self + (uint)GL.gentity_t.active) == 1 && Scr_IsSystemActive())
            GscVm.Scr_NotifyNum(inst, mem.I32(self + GE.s_number), 0, scr_const["turret_deactivate"], 0);
        mem.U8(self + (uint)GL.gentity_t.active) = 0;
        EntHandle_SetEnt(info + TI.manualTarget, 0);
        EntHandle_SetEnt(info + TI.target, 0);
        SentientHandle_SetSentient(info + TI.detachSentient, 0);                                // 0048da40 (GSentient.cs)
        mem.U8(info + TI.inuse) = 0;
        mem.U32(self + (uint)GL.gentity_t.pTurretInfo) = 0;
    }

    // ===== turret_SetState(self, state) (server 0063d0a0; inlined in t6mp, e.g. 0064f63f..0064f671) =====
    // A change between idle (0) and busy notifies "turretstatechange"; s.lerp.u.turret.flags bit 4 mirrors "busy".
    void turret_SetState(uint self, int state)
    {
        uint info = TurretInfoOf(self);
        if ((mem.I32(info + TI.state) != 0) != (state != 0))
            TurretNotify(self, turretConst.turretstatechange);                                  // GTurretTargeting.cs
        mem.I32(info + TI.state) = state;
        if (mem.I32(TurretInfoOf(self) + TI.state) != 0)
            mem.I32(self + TurretLerpFlags) |= 4;
        else
            mem.I32(self + TurretLerpFlags) &= ~4;
    }

    // ===== t6mp 00677b70: turret_think_init(self) (entityHandlers[0x11].think; server 0063f010) =====
    // The turret becomes handler 0x12; gunAngles[2] = 0; a linked turret follows its parent (G_GeneralLink 00629c80); a
    // drop pitch still at its spawn value -90 is measured from the model (0059c960).
    void turret_think_init(uint self)
    {
        mem.U8(self + GE.handler) = TurretHandler;
        mem.I32(self + GE.nextthink) = level_time + 50;
        mem.F32(self + TurretGunAngles + 8) = 0.0f;
        if (mem.U32(self + (uint)GL.gentity_t.tagInfo) != 0)
            G_GeneralLink(self);
        if (mem.F32(TurretInfoOf(self) + TI.dropPitch) == -90.0f)
            turret_RestoreDefaultDropPitch(self);
    }

    // ===== t6mp 0064f550: turret_think(self) (entityHandlers[0x12].think; server 0063f4f0) =====
    void turret_think(uint self)
    {
        using var scope = T6Profile.Scope(T6ProfileScopes.TurretThink);
        uint info = TurretInfoOf(self);
        mem.F32(info + TI.previousAngles) = mem.F32(self + TurretGunAngles);
        mem.F32(info + TI.previousAngles + 4) = mem.F32(self + TurretGunAngles + 4);
        mem.F32(info + TI.previousAngles + 8) = mem.F32(self + TurretGunAngles + 8);
        mem.I32(self + GE.nextthink) = level_time + 50;
        mem.F32(self + TurretGunAngles + 8) = 0.0f;
        if (mem.U32(self + (uint)GL.gentity_t.tagInfo) != 0)
            G_GeneralLink(self);
        ushort ownerNum = mem.U16(self + GE.r_ownerNum);
        uint owner = T6GameMemory.Ent(ownerNum == 0 ? 0x3ff : ownerNum - 1);                    // 0064f5bb..0064f5d7
        turret_UpdateOverheating(self, owner);                                                  // 0064f5dc 0086fdb0
        uint current = TurretInfoOf(self);
        if (mem.I32(current + TI.fireTime) <= 0)
        {
            mem.I32(current + TI.fireTime) = 0;
            mem.I32(self + GE.s_eFlags) &= ~0x40;
        }
        mem.I32(current + TI.fireTime) -= 50;
        turret_UpdateSound(self);                                                               // 0064f5fe 0086e240
        int flags = mem.I32(info + TI.flags);
        if ((flags & TURRET_FLAG_AUTO) != 0 && (flags & TURRET_FLAG_AI) == 0)
        {
            turret_think_auto_nonai(self);                                                      // 0064f610 0086fd10
            return;
        }
        // Not remotely controlled (s.lerp.eFlags2 0x10000000): back to the default position (turret_ReturnToDefaultPos,
        // server 0063d1c0, inlined at 0064f625): the drop pitch, yaw 0, idle, not manned.
        if ((mem.U32(self + GE.s_lerp + GL.LerpEntityState.eFlags2) & 0x10000000) != 0)
            return;
        Span<float> desired = [mem.F32(TurretInfoOf(self) + TI.dropPitch), 0.0f];
        turret_SetState(self, 0);
        turret_UpdateTargetAngles(self, desired, false);                                        // 0064f67e 0086e890
    }

    void RegisterTurretBuiltins()
    {
        Fn(0x00848740, g => g.GScr_SpawnTurret());
        RegisterTurretMethods();                                                                // GTurretMethods.cs
        RegisterTurretTargetMethods();                                                          // GTurretTargeting.cs
        RegisterTurretPlayerMethods();                                                          // GTurretPlayer.cs
    }
}
