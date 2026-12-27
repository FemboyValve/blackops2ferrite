using System.Numerics;
using T6.Content.Gsc;

namespace T6.Game;

// Zombie damage, pain and death: the finishactordamage method the gametype's actor damage callback ends with, the actor
// entity handler's pain / die (entityHandlers[2]), Scr_ActorKilled, Actor_ForceState, and the species 2 death (AIS_DEATH 6)
// and pain (AIS_PAIN 7) states with their owners.
internal sealed partial class T6ServerGame
{
    void RegisterActorDeathMethods()
    {
        Method(0x0090b370, (g, e) => g.ActorCmd_FinishActorDamage(e));                         // t6zm 00909740
    }

    // ===== t6zm 00909740: ActorCmd_FinishActorDamage(inflictor, attacker, damage, dflags, mod, weapon, point, dir, hitLoc,
    //       timeOffset, boneIndex) =====
    void ActorCmd_FinishActorDamage(scr_entref_t entref)
    {
        uint actor = entref.classnum == 0 ? mem.U32(T6GameMemory.Ent(entref.entnum) + GL.gentity_t.actor) : 0;
        if (actor == 0)
        {
            GscVm.Scr_ObjectError(inst, "not an actor");                                        // 00909770 004e62d0
            return;
        }
        uint inflictor = WorldEntity, attacker = WorldEntity;
        float[]? point = null, dir = null;
        int damage = GscVm.Scr_GetInt(inst, 2);                                                 // 00909797
        if (damage <= 0)
            return;
        if (GscVm.Scr_GetType(inst, 0) != 0 && GscVm.Scr_GetPointerType(inst, 0) == VarEntity)
            inflictor = SpawnScrGetEntity(0);                                                   // 009097d0 0069ae80
        if (GscVm.Scr_GetType(inst, 1) != 0 && GscVm.Scr_GetPointerType(inst, 1) == VarEntity)
            attacker = SpawnScrGetEntity(1);                                                    // 009097ff
        int dflags = GscVm.Scr_GetInt(inst, 3);                                                 // 0090980e
        int mod = G_MeansOfDeathFromScriptParam(4);                                             // 00909819 004c87a0
        uint weapon = G_GetWeaponForFullName(S(GscVm.Scr_GetString(inst, 5)));                  // 00909826 0050b160 -> 005dda90
        if (GscVm.Scr_GetType(inst, 6) != 0)
        {
            point = new float[3];
            GscVm.Scr_GetVector(inst, 6, point);                                                // 0090984c
        }
        if (GscVm.Scr_GetType(inst, 7) != 0)
        {
            dir = new float[3];
            GscVm.Scr_GetVector(inst, 7, dir);                                                  // 00909875
        }
        int hitLoc = HitLocFromConst((ushort)GscVm.Scr_GetConstString(inst, 8));                // 00909889 00497d90 -> 006e7790
        int timeOffset = GscVm.Scr_GetInt(inst, 9);                                             // 0090989c
        ushort boneIndex = (ushort)GscVm.Scr_GetInt(inst, 10);                                  // 009098a9
        if (mem.I32(actor + 0x1bc8) == 0)                                                       // Physics.bIsAlive
        {
            GscVm.Scr_Error(inst, "Trying to do damage to a actor that is already dead", false);   // 009098ca 006a09c0
            return;
        }
        float[] dirNormal = dir != null ? Vec3NormalizeTo(dir) : [0f, 0f, 0f];                  // 009098e5..0090995f
        uint ent = mem.U32(actor + 4);
        if (!IsWeaponNone(weapon) && WeaponDefs.Def(weapon).weapType == T6WeapType.WEAPTYPE_BULLET && IsBulletImpactMOD(mod))
        {
            if (point == null)
                throw Trap(0x0090999f, "finishActorDamage: a bullet impact without a point (retail reads an uninitialised vector)");
            uint origin = ent + GE.r_currentOrigin;
            float[] offset = [point[0] - mem.F32(origin), point[1] - mem.F32(origin + 4), point[2] - mem.F32(origin + 8)];
            uint hitEvent = G_TempEntity(offset, 0x3e);                                         // 009099e5 0085c790
            mem.U32(hitEvent + (uint)(GL.gentity_t.s + GL.entityState_s.weapon)) = weapon;
            mem.U32(hitEvent + (uint)(GL.gentity_t.s + GL.entityState_s.eventParm)) = DirToByte(dirNormal);   // 009099f7 004a1320
            mem.U8(hitEvent + (uint)(GL.gentity_t.s + GL.entityState_s.un1)) = (byte)(hitLoc == 2 ? 1 : 0);
            mem.U8(hitEvent + (uint)(GL.gentity_t.s + GL.entityState_s.surfType)) = 7;
            mem.U16(hitEvent + (uint)(GL.gentity_t.s + GL.entityState_s.index)) = boneIndex;
            mem.U16(hitEvent + (uint)(GL.gentity_t.s + GL.entityState_s.otherEntityNum)) = mem.U16(attacker + GE.s_number);
            mem.U16(hitEvent + (uint)(GL.gentity_t.s + GL.entityState_s.groundEntityNum)) = mem.U16(ent + GE.s_number);
        }
        _ = DvarBool("g_debugDamage");                                                          // 00909a4c 005468c0: the value is unused
        mem.I32(ent + GE.health) -= damage;                                                     // 00909a54
        string weaponName = T6BgWeaponsAttach.GetWeaponName(WeaponDefs, weapon);                // 00909a6a 005f94f0
        G_DamageNotify(scr_const["damage"], ent, attacker, dir, point, damage, mod, dflags, 0, 0, weaponName, 0);   // 00909a99 00545af0
        int handler = mem.U8(ent + GE.handler);
        if (mem.I32(ent + GE.health) > 0)
        {
            Actor_CallPainHandler(handler, ent, attacker, damage, point, mod, dirNormal, hitLoc, weapon);   // 00909b54 [d431f4]
            return;
        }
        if (mem.I32(ent + GE.health) < -999)
            mem.I32(ent + GE.health) = -999;                                                    // 00909ab6
        Scr_AddEntity(attacker);                                                                // 00909ac3 0055b500
        GscVm.Scr_NotifyNum(inst, mem.I32(ent + GE.s_number), 0, scr_const["death"], 1);        // 00909ad6 0069f070
        Actor_CallDieHandler(handler, ent, inflictor, attacker, damage, mod, weapon, dirNormal, hitLoc, timeOffset);   // 00909b15 [d431fc]
    }

    // entityHandlers (t6zm 00d431e0, 0x30 a row): only the actor row (2: pain 004dd920, die 004f3220) is an actor's.
    void Actor_CallPainHandler(int handler, uint ent, uint attacker, int damage, float[]? point, int mod, float[] dir, int hitLoc,
        uint weapon)
    {
        if (handler != 2)
            throw Trap(0x00d431f4 + (uint)handler * 0x30, $"finishActorDamage: entityHandlers[{handler}].pain is not an actor handler");
        Actor_Pain(ent, attacker, damage, point, mod, dir, hitLoc, weapon);
    }

    void Actor_CallDieHandler(int handler, uint ent, uint inflictor, uint attacker, int damage, int mod, uint weapon, float[] dir,
        int hitLoc, int timeOffset)
    {
        if (handler != 2)
            throw Trap(0x00d431fc + (uint)handler * 0x30, $"finishActorDamage: entityHandlers[{handler}].die is not an actor handler");
        Actor_Die(ent, inflictor, attacker, damage, mod, weapon, dir, hitLoc, timeOffset);
    }

    // The yaw of the damage relative to the entity: (vectoyaw(dir) - yaw) / 360 on the x87 stack (one rounding), then its
    // signed wrap (x - floor(x + 0.5)) * 360 truncated (cvttss2si).
    int Actor_DamageYaw(uint ent, float[] dir)
    {
        float yaw = Actor_VecToYaw(dir[0], dir[1]);                                             // 00579730
        float turns = (float)(((double)yaw - mem.F32(ent + GE.r_currentAngles + 4)) * (double)(1f / 360f));
        float wrapped = (turns - T6Angles.SseFloor(turns + 0.5f)) * 360f;
        return Cvttss2si(wrapped);
    }

    static int Cvttss2si(float value) =>
        float.IsNaN(value) || value >= 2147483648f || value < -2147483648f ? int.MinValue : (int)value;

    // The painDeath record (actor +1dc..+1f4) both handlers fill.
    void Actor_StoreDamage(uint actor, uint ent, int damage, float[] dir, int hitLoc, int mod)
    {
        mem.I32(actor + 0x1dc) = damage;                                                        // iDamageTaken
        mem.F32(actor + 0x1e4) = dir[0];                                                        // damageDir
        mem.F32(actor + 0x1e8) = dir[1];
        mem.F32(actor + 0x1ec) = dir[2];
        mem.I32(actor + 0x1e0) = Actor_DamageYaw(ent, dir);                                     // iDamageYaw
        sl.Scr_SetString(ref mem.U16(actor + 0x1f0), hitLocConstNames_[hitLoc]);               // damageHitLoc (006bbe10, 005b68f0)
        sl.Scr_SetString(ref mem.U16(actor + 0x1f4), ModConst(mod));                            // damageMod (d42f08)
    }

    // ===== t6zm 004f3220: Actor_Die(self, inflictor, attacker, damage, mod, weapon, dir, hitLoc, timeOffset) =====
    void Actor_Die(uint self, uint inflictor, uint attacker, int damage, int mod, uint weapon, float[] dir, int hitLoc, int timeOffset)
    {
        uint actor = mem.U32(self + GL.gentity_t.actor);
        Actor_StoreDamage(actor, self, damage, dir, hitLoc, mod);
        uint named = weapon;
        if (inflictor != 0)
        {
            named = G_GetWeaponForEntity(inflictor);                                            // 004f3339 005b1250
            if (IsWeaponNone(named))
                named = weapon;
        }
        sl.Scr_SetStringFromCharString(ref mem.U16(actor + 0x1f2),
            Z(T6BgWeaponsAttach.GetWeaponName(WeaponDefs, named)));                             // 004f337c 004b9370
        if (mem.I32(actor + 0x10 + mem.U32(actor + 0x40) * 4) == 6)
            return;                                                                             // already in AIS_DEATH
        Scr_ActorKilled(self, inflictor, attacker, damage, mod, weapon, dir, hitLoc, timeOffset);   // 004f33c1 0044cd00
        Actor_ForceState(actor, 6);                                                             // 004f33d0 00438240
        mem.I32(actor + 0x1bc8) = 0;                                                            // Physics.bIsAlive
        EntHandle_SetEnt(mem.U32(self + GL.gentity_t.sentient) + 0x34, attacker);               // 004f33e9 005ab590: lastAttacker
        sl.Scr_SetString(ref mem.U16(self + GE.targetname), 0);                                 // 004f33f7
        mem.U32(self + GE.s_eFlags) |= 0x40000;
        Actor_KillAnimScript(actor);                                                            // 004f3408 00680c20
    }

    // ===== t6zm 004dd920: Actor_Pain(self, attacker, damage, point, mod, dir, hitLoc, weapon) =====
    void Actor_Pain(uint self, uint attacker, int damage, float[]? point, int mod, float[] dir, int hitLoc, uint weapon)
    {
        uint actor = mem.U32(self + GL.gentity_t.actor);
        Actor_StoreDamage(actor, self, damage, dir, hitLoc, mod);
        if (attacker != 0)
            sl.Scr_SetStringFromCharString(ref mem.U16(actor + 0x1f2),
                Z(T6BgWeaponsAttach.GetWeaponName(WeaponDefs, weapon)));                        // 004dda57 004b9370
        Actor_SpeciesPain(actor);                                                               // 004dda9e [AIFuncTable + 0x18]
        uint sentient = mem.U32(actor + 8);
        EntHandle_SetEnt(mem.U32(self + GL.gentity_t.sentient) + 0x34, attacker);               // 004ddaaa 005ab590: lastAttacker
        uint attackerSentient = mem.U32(attacker + GL.gentity_t.sentient);
        if (attackerSentient != 0)
            mem.I32(Actor_SentientInfo(actor, attackerSentient) + 0xc) = level_time;            // 004ddabd 004ced60
        if (mem.U16(sentient + 0x38) != 0 || mem.U8(actor + 0x1d8) == 0 || mem.I32(actor + 0x204) >= damage ||
            mem.U8(actor + 0x1d9) != 0)
            return;                                                                             // syncedMelee, allowPain, minPainDamage, blockingPain
        if (Actor_PushState(actor, 7))                                                          // 004ddaf4 004abd20
            Actor_KillAnimScript(actor);                                                        // 004ddb09 00680c20
    }

    // AIFuncTable[species][state] + 0x18: every populated species 2 row holds 00a31500, a bare RET.
    void Actor_SpeciesPain(uint actor)
    {
        int state = mem.I32(actor + 0x10 + mem.U32(actor + 0x40) * 4);
        if (mem.I32(actor + 0xc) != 2 || state is not (1 or 4 or 6 or 7 or 9 or 10 or 11))
            throw Trap(0x00d663e4, $"AIFuncTable[{mem.I32(actor + 0xc)}][{state}] + 0x18: the pain callback is not ported");
    }

    // ===== t6zm 0044cd00: Scr_ActorKilled(self, inflictor, attacker, damage, mod, weapon, dir, hitLoc, timeOffset) =====
    void Scr_ActorKilled(uint self, uint inflictor, uint attacker, int damage, int mod, uint weapon, float[]? dir, int hitLoc,
        int timeOffset)
    {
        GscVm.Scr_AddInt(inst, timeOffset);                                                     // 0044cd0d 00441700
        GscVm.Scr_AddConstString(inst, hitLocConstNames_[hitLoc]);                              // 0044cd25 004fa0d0
        AddVectorOrUndefined(dir);                                                              // 0044cd3b / 0044cd47
        AddString(T6BgWeaponsAttach.GetWeaponName(WeaponDefs, weapon));                         // 0044cd69 006b3960
        AddMeansOfDeath(mod);                                                                   // 0044cd8a / 0044cd98 "badMOD"
        GscVm.Scr_AddInt(inst, damage);                                                         // 0044cdaa
        AddEntityOrUndefined(attacker);                                                         // 0044cdc0 / 0044cdcc
        AddEntityOrUndefined(inflictor);                                                        // 0044cde2 / 0044cdee
        Scripts.ExecEntThreadAndFree(this, mem.I32(self + GE.s_number), g_scr_data.gametype_actorkilled, 8);   // 0044ce07 0055fcf0
    }

    // ===== t6zm 00438240: Actor_ForceState (ECX actor, EDX state) =====
    // Every pushed state finishes (its pfnFinish, next = the forced state) and is popped; the queue is replaced by one SET.
    void Actor_ForceState(uint actor, int state)
    {
        while (mem.U32(actor + 0x40) > 0)
        {
            Actor_StateFinish(actor, mem.I32(actor + 0x10 + Actor_StateDepth(actor) * 4), state);   // 0043826c [table + 4]
            --mem.U32(actor + 0x40);
        }
        mem.U32(actor + 0xb4) = 0;
        mem.U32(actor + 0xd0) = 0;
        mem.I32(actor + 0x4c) = 1;
        mem.I32(actor + 0x50) = state;
        mem.U32(actor + 0xb4) = 1;
        Actor_SimplifyStateTransitions(actor);                                                  // 004382a6 0090a360
        mem.I32(actor + 0xb8 + mem.U32(actor + 0xd0) * 4) = state;
        mem.I32(actor + 0x2b0) = mem.I32(actor + 0x2ac) = 0;                                    // 004382bc 004041c0
    }

    // ===== t6zm 00431340: AIFuncTable[2][AIS_DEATH].pfnStart =====
    bool Actor_Zombie_Death_Start(uint actor, int previous)
    {
        uint sentient = mem.U32(actor + 8);
        mem.U16(actor + 0x341) = 0;                                                             // 00431344 006836e0
        mem.U32(actor + 0x2b0) = mem.U32(actor + 0x2ac) = 0;
        Sentient_ClaimNode(sentient, 0);                                                        // 0043134e 0048a8e0
        int team = mem.I32(sentient + 4);
        uint node = Sentient_NearestNode(sentient);                                             // 00431359 005f87d0
        if (node != 0)
            Path_MarkAllConnectedNodesDangerous(node, team);                                    // 00431364 004b6120
        uint ent = mem.U32(actor + 4);
        if (mem.I32(actor + 0x528) != 8 && mem.U32(ent + 0x2a4) == 0 && !Actor_MotionIsProne(actor))   // anim mode, tagInfo, 0050d060
        {
            byte trType = mem.U8(ent + 0xc);
            if (trType < 0xc || trType > 0xe)
            {
                mem.I32(actor + 0x22c) = level_time;                                            // ProneInfo
                mem.U8(actor + 0x22a) = 1;
                mem.U8(actor + 0x228) = 1;
                mem.I32(actor + 0x230) = 500;
                mem.F32(actor + 0x238) = 0f;
                mem.F32(actor + 0x23c) = 0f;
                Actor_OrientCorpseToGround(ent, false);                                         // 004313e1 00654590
            }
        }
        Actor_SetSubState(actor, 200);                                                          // 004313f0 0057ddd0: STATE_DEATH_PRECLEANUP
        return true;
    }

    // The inlined Actor_Death_Cleanup: AI_EV_DEATH (7) to the own team (00690810), dissociation, and the path cleared.
    void Actor_ZombieDeathCleanup(uint actor)
    {
        uint sentient = mem.U32(actor + 8);
        Actor_BroadcastSentientEvent(sentient, 7);                                              // 00690810
        Sentient_Dissociate(sentient);                                                          // 00499a60
        Actor_ClearPath(actor);                                                                 // 0054b450
    }

    // ===== t6zm 00690810: Actor_BroadcastTeamEvent (ECX sentient, EDX event) =====
    // A point event at the sentient's entity origin, to its own team, radius 0 (the event's default distance).
    void Actor_BroadcastSentientEvent(uint sentient, int eventType)
    {
        uint ent = mem.U32(sentient);
        Actor_BroadcastPointEvent(ent, eventType, 1 << (mem.I32(sentient + 4) & 31), EntOrigin(ent), 0f);   // 00690830 00458d60
    }

    // ===== t6zm 00514330: AIFuncTable[2][AIS_DEATH].pfnThink =====
    int Actor_Zombie_Death_Think(uint actor)
    {
        // +26b0 pszDebugInfo = "death" (00bea5f4): a debug display string.
        uint level = Actor_StateDepth(actor);
        if (mem.I32(actor + 0x28 + level * 4) == 200 && level_time - mem.I32(actor + 0x44) >= 800)
        {
            Actor_ZombieDeathCleanup(actor);
            Actor_SetSubState(actor, 201);                                                      // 00514382: STATE_DEATH_POSTCLEANUP
        }
        if (Actor_IsSpeciesAnimScript(actor, mem.U32(actor + 0x508), AnimScriptDeath) && !Actor_IsAnimScriptAlive(actor))
        {
            if (mem.I32(actor + 0x28 + Actor_StateDepth(actor) * 4) == 200)
                Actor_ZombieDeathCleanup(actor);
            return ActorThinkMoveToBodyQueue;
        }
        Actor_SetOrientMode(actor, 1);                                                          // 005143e0 005afdd0: AI_ORIENT_DONT_CHANGE
        Actor_AnimDeath(actor);                                                                 // 005143e7 005a2ef0
        Actor_PostThink(actor);                                                                 // 005143ee 004b5850
        if (level_time >= mem.I32(actor + 0x44) + 500)
        {
            uint ent = mem.U32(actor + 4);
            mem.I32(ent + GE.r_contents) = mem.I32(actor + 0x1f8);                              // painDeath.deathContents
            SV_LinkEntity(ent);                                                                 // 00514417 005b8300
        }
        return ActorThinkDone;
    }

    // ===== t6zm 005a2ef0: Actor_AnimDeath (ECX) =====
    // The species death script, in the script's own anim mode when it set one, else AI_ANIM_USE_BOTH_DELTAS.
    void Actor_AnimDeath(uint actor)
    {
        int mode = mem.I32(actor + 0x52c);
        Actor_SetAnimScript(actor, Actor_SpeciesAnimScript(mem.I32(actor + 0xc), AnimScriptDeath), 0, mode != 0 ? mode : 4);   // 006728a0
        mem.U8(actor + 0x524) = 0;
    }

    // ===== t6zm 004c49c0: Actor_AnimPain (ECX) =====
    void Actor_AnimPain(uint actor)
    {
        Actor_SetAnimScript(actor, Actor_SpeciesAnimScript(mem.I32(actor + 0xc), AnimScriptPain), 0, 4);   // 004c49d9 006728a0
        mem.U8(actor + 0x524) = 0;
    }

    // ===== t6zm 00412c60: AIFuncTable[2][AIS_PAIN].pfnStart =====
    bool Actor_Zombie_Pain_Start(uint actor, int previous)
    {
        mem.I32(actor + 0x1d4) = level_time;                                                    // painDeath.iPainTime
        Actor_ClearPath(actor);                                                                 // 00412c6e 0054b450
        Actor_AnimPain(actor);                                                                  // 00412c75 004c49c0
        GscVm.Scr_NotifyNum(inst, mem.I32(mem.U32(actor + 4) + GE.s_number), 0, scr_const["pain"], 0);   // 00412c88 0069f070
        return true;
    }

    // ===== t6zm 006993f0: AIFuncTable[2][AIS_PAIN].pfnFinish =====
    void Actor_Zombie_Pain_Finish(uint actor, int next)
    {
        uint sentient = mem.U32(actor + 8);
        if (mem.U16(sentient + 0x34) == 0)
            return;
        Actor_BroadcastSentientEvent(sentient, 5);                                              // 00699402 00690810: AI_EV_PAIN
        EntHandle_SetEnt(sentient + 0x34, 0);                                                   // 0069940f 005ab590
    }

    // ===== t6zm 004cb750: AIFuncTable[2][AIS_PAIN].pfnThink =====
    int Actor_Zombie_Pain_Think(uint actor)
    {
        // +26b0 pszDebugInfo = "pain" (00c4adac): a debug display string.
        if (level_time > mem.I32(actor + 0x1d4) && !Actor_IsAnimScriptAlive(actor))             // 004cb76a 00654010
        {
            Actor_PopState(actor);                                                              // 004cb775 00682590
            return ActorThinkRepeat;
        }
        uint sentient = mem.U32(actor + 8);
        if (mem.U16(sentient + 0x34) != 0 && level_time - mem.I32(actor + 0x1d4) >= 500)
        {
            Actor_BroadcastSentientEvent(sentient, 5);                                          // 004cb7a2 00690810
            EntHandle_SetEnt(sentient + 0x34, 0);                                               // 004cb7af 005ab590
        }
        Actor_PreThink(actor);                                                                  // 004cb7b6 006b6d10
        Actor_SetOrientMode(actor, 1);                                                          // 004cb7c2 005afdd0
        Actor_AnimPain(actor);                                                                  // 004cb7c9 004c49c0
        Actor_PostThink(actor);                                                                 // 004cb7d0 004b5850
        return ActorThinkDone;
    }

    // ===== t6zm 004b6120: Path_MarkAllConnectedNodesDangerous(node, team) =====
    // The node and every node it links to: a node still dangerous to the team stays so for 60 s, any other for 15 s.
    void Path_MarkAllConnectedNodesDangerous(uint node, int team)
    {
        var zone = Database.Memory;
        int now = level_time;
        void Mark(uint target)
        {
            uint slot = target + 0x54 + (uint)(team * 4);
            zone.W32(slot, unchecked((uint)(zone.I32(slot) > now ? now + 15000 + 45000 : now + 15000)));
        }
        Mark(node);
        uint links = zone.U32(node + 0x40);
        for (int i = 0; i < zone.U16(node + 0x3c); ++i)
            Mark(PathNodeAt(PathNodes, zone.U16(links + (uint)(i * 0x10) + 4)));
    }

    // ===== t6zm 00654590: Actor_OrientCorpseToGround(ent, smooth) =====
    // With ProneInfo.prone (+228): the body plant angles at the entity (clip mask without 0x8000 / 0x2000000), straight into
    // the prone pitch (+238), roll (+23c) and height (+234); smoothing moves each toward its plant value at most 12 degrees
    // (0.6 for the height) a call.
    void Actor_OrientCorpseToGround(uint ent, bool smooth)
    {
        uint actor = mem.U32(ent + GL.gentity_t.actor);
        if (mem.U8(actor + 0x228) == 0)
            return;
        uint mask = mem.U32(ent + GE.clipmask) & 0xfdff7fff;
        float yaw = mem.F32(ent + GE.r_currentAngles + 4);
        Vector3 origin = EntOrigin(ent);
        int number = mem.I32(ent + GE.s_number);
        if (!smooth)
        {
            Actor_GetBodyPlantAngles(number, mask, origin, yaw, out float p, out float r, out float h);   // 0065482e 0065ff90
            mem.F32(actor + 0x238) = p;
            mem.F32(actor + 0x23c) = r;
            mem.F32(actor + 0x234) = h;
            return;
        }
        Actor_GetBodyPlantAngles(number, mask, origin, yaw, out float pitch, out float roll, out float height);   // 006545ea
        mem.F32(actor + 0x238) = Actor_ApproachPlantAngle(mem.F32(actor + 0x238), pitch);
        mem.F32(actor + 0x23c) = Actor_ApproachPlantAngle(mem.F32(actor + 0x23c), roll);
        float current = mem.F32(actor + 0x234), delta = height - current;
        const float maxHeightStep = 0.6f;                                                       // c7b9e0
        if (MathF.Abs(delta) > maxHeightStep)
            mem.F32(actor + 0x234) = (0f <= delta ? 1f : -1f) * maxHeightStep + current;
        else
            mem.F32(actor + 0x234) = height;
    }

    // The wrapped difference (target - current) / 360 -> (x - floor(x + 0.5)) * 360; beyond 12 degrees (c7b9dc) one 12 degree
    // step toward it, else the target.
    static float Actor_ApproachPlantAngle(float current, float target)
    {
        float turns = (target - current) * (1f / 360f);
        float delta = (turns - T6Angles.SseFloor(turns + 0.5f)) * 360f;
        const float maxStep = 12f;
        if (MathF.Abs(delta) > maxStep)
            return (0f <= delta ? 1f : -1f) * maxStep + current;
        return target;
    }

    // ===== t6zm 0065ff90: Actor_GetBodyPlantAngles(entNum, clipMask, origin, yaw, pitch, roll, height) =====
    void Actor_GetBodyPlantAngles(int number, uint mask, Vector3 origin, float yaw, out float pitch, out float roll, out float height)
    {
        Actor_YawVectors(yaw, out Vector3 forward, out Vector3 right);                          // 0065fffb 006a9af0
        float plant = Actor_SetBodyPlantAngle(number, mask, origin, origin, forward, out pitch);   // 00660019 008fccb0
        if (30f > MathF.Abs(pitch))                                                             // bdaf44
        {
            float rollPlant = Actor_SetBodyPlantAngle(number, mask, origin, origin, right, out roll);   // 00660055
            plant = (rollPlant + plant) * 0.5f;
        }
        else
            roll = 0f;
        height = plant - origin.Z;
        if (!(0f > height))
            return;
        // 0066009d..: below the origin: a body box (actorMins / actorMaxs c7b93c / c7b948) sight-traced one unit straight down;
        // when it is clear the height is 0, else the slot shared with the hit number keeps the hit number's bits. The
        // context (004d8fd0: mask, pass entities 0x3ff, no static models / locational) gets the entity number in its
        // primitive pointer (+4) with no primitives, so no entity is passed.
        int hitNum = -1;
        bool clear = SV_SightTraceCapsule(ref hitNum, [origin.X, origin.Y, origin.Z], [-15f, -15f, 0f], [15f, 15f, 48f],
            [origin.X, origin.Y, origin.Z - 1f], new SightContext(mask, StaticModels: false, Locational: false));   // 00660111 005fb290
        height = clear ? 0f : BitConverter.Int32BitsToSingle(hitNum);
    }

    // ===== t6zm 006a9af0: YawVectors(yaw, forward, right) =====
    // forward (cos, sin, 0), right (sin, -cos, 0) of the yaw in degrees (c51074), x87 fsincos.
    static void Actor_YawVectors(float yaw, out Vector3 forward, out Vector3 right)
    {
        T6View.SinCos(yaw * 0.0174532924f, out float sin, out float cos);
        forward = new(cos, sin, 0f);
        right = new(sin, -cos, 0f);
    }

    // ===== t6zm 008fccb0: Actor_SetBodyPlantAngle(entNum, clipMask, center, angle; origin @ECX, dir @EAX) =====
    // Ground under a point 10.9 units ahead of (then behind) the origin, traced with a 4x4x8 box from 30 units up; the angle
    // is the pitch of the line between the two ground points, the result the mean of the centre, front and back heights.
    float Actor_SetBodyPlantAngle(int number, uint mask, Vector3 origin, Vector3 center, Vector3 dir, out float angle)
    {
        Vector3 mins = new(-4f, -4f, 0f), maxs = new(4f, 4f, 8f);                               // c09510 / c62604 / c5dc2c
        float drop = 30f;                                                                       // bdaf44
        uint ent = T6GameMemory.Ent(number), actor = mem.U32(ent + GL.gentity_t.actor);
        if (actor != 0 && mem.I32(actor + 0xc) is 0 or 3)
            drop = 45f;                                                                         // 008fcd3d 004d52a0 IsDog: c1c790
        const float reach = 10.9f;                                                              // c55194
        Vector3? Ground(bool ahead)
        {
            Vector3 start = new(origin.X, origin.Y, origin.Z + 30f);
            Vector3 end = ahead
                ? new(dir.X * reach + start.X, dir.Y * reach + start.Y, dir.Z * reach + start.Z)
                : new(start.X - dir.X * reach, start.Y - dir.Y * reach, start.Z - dir.Z * reach);
            T6Trace trace = GTraceWorld.HandlerTrace(start, mins, maxs, end, number, mask);    // 006f0360
            float f = trace.Fraction;
            if (f == 0f)
                return null;
            Vector3 top = new((end.X - start.X) * f + start.X, (end.Y - start.Y) * f + start.Y, (end.Z - start.Z) * f + start.Z);
            Vector3 bottom = new(top.X, top.Y, origin.Z - drop);
            trace = GTraceWorld.HandlerTrace(top, mins, maxs, bottom, number, mask);           // 006f0360
            f = trace.Fraction;
            if (trace.StartSolid || !(1f > f))
                return center;
            return new((bottom.X - top.X) * f + top.X, (bottom.Y - top.Y) * f + top.Y, (bottom.Z - top.Z) * f + top.Z);
        }
        if (Ground(true) is not Vector3 front)
        {
            angle = 0f;
            return center.Z;
        }
        if (Ground(false) is not Vector3 back)
        {
            angle = 0f;
            return center.Z;
        }
        if (front.X == back.X && front.Y == back.Y && front.Z == back.Z)
            angle = 0f;
        else
        {
            float pitch = Actor_VecToPitch(front.X - back.X, front.Y - back.Y, front.Z - back.Z);   // 008fd18c 00626610
            float turns = (float)((double)pitch * (double)(1f / 360f));                         // x87 fmul bcc8c0, fstp
            angle = (turns - T6Angles.SseFloor(turns + 0.5f)) * 360f;
        }
        return (center.Z + front.Z + back.Z) * 0.33333334f;                                     // c218bc
    }

    // ===== t6zm 00626610: vectopitch(v) =====
    // Straight up or down: 270 or 90; else atan2(z, |xy|) in doubles, to degrees in singles (* -180 * 1/pi), +360 when negative.
    static float Actor_VecToPitch(float x, float y, float z)
    {
        if (y == 0f && x == 0f)
            return -z >= 0f ? 90f : 270f;
        float forward = MathF.Sqrt(x * x + y * y);
        float pitch = (float)T6Sse2Atan2.Atan2(z, forward);
        pitch = pitch * -180f;
        pitch = pitch * 0.31830987f;                                                            // c5b6e8
        return (pitch >= 0f ? 0f : 360f) + pitch;
    }

}
