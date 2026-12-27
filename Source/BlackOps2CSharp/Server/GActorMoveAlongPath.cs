using System.Numerics;

namespace T6.Game;

// The exposed state's movement and animation-script selection: Actor_MoveAlongPathWithTeam (t6zm 006de340), the
// Actor_Anim* script choosers, the exposed combat / noncombat substates and Actor_PostThink (004b5850).
internal sealed partial class T6ServerGame
{
    // g_animScriptTable[species] (t6zm 02dfea34): scr_anim_t, one 12-byte scr_animscript_t per slot. The zombie set
    // (00845bd0, base 023ff4c8) and the zombie dog set (00845c80, base 024001d0) load the slots below; every other
    // slot of the table stays zero (no function, no name).
    const uint AnimScriptCombat = 0x00, AnimScriptDeath = 0x78, AnimScriptInit = 0x90, AnimScriptPain = 0x9c,
        AnimScriptMove = 0xb4, AnimScriptScripted = 0xc0, AnimScriptStop = 0xcc, AnimScriptGrenadeCower = 0xd8,
        AnimScriptFlashed = 0xe4, AnimScriptJump = 0xf0, AnimScriptTurn = 0xfc;
    static readonly uint[] ZombieAnimScriptSlots = [0x00, 0x78, 0x90, 0x9c, 0xb4, 0xc0, 0xcc, 0xe4, 0xf0, 0xfc];
    static readonly uint[] ZombieDogAnimScriptSlots = [0x00, 0x78, 0x90, 0x9c, 0xb4, 0xcc, 0xe4, 0xf0, 0xfc];
    readonly Dictionary<(int Species, uint Slot), uint> actorSpeciesAnimScripts = [];

    // The managed descriptor of &g_animScriptTable[species]->slot (descriptor identity = table slot identity).
    uint Actor_SpeciesAnimScript(int species, uint slot)
    {
        if (actorSpeciesAnimScripts.TryGetValue((species, slot), out uint id)) return id;
        (uint[] handles, ushort[] names, uint[] slots) = species switch
        {
            2 => (g_scr_data.zombieAnim, g_scr_data.zombieAnimName, ZombieAnimScriptSlots),
            3 => (g_scr_data.zombieDogAnim, g_scr_data.zombieDogAnimName, ZombieDogAnimScriptSlots),
            _ => throw Trap(0x02dfea34, $"g_animScriptTable[{species}] is not loaded by the zombies animscripts"),
        };
        int index = Array.IndexOf(slots, slot);
        id = Actor_RegisterAnimationScript(index < 0 ? new(0, 0, 0) : new(handles[index], 0, names[index]));
        actorSpeciesAnimScripts[(species, slot)] = id;
        return id;
    }

    bool Actor_IsSpeciesAnimScript(uint actor, uint descriptor, uint slot) =>
        descriptor != 0 && actorSpeciesAnimScripts.TryGetValue((mem.I32(actor + 0xc), slot), out uint id) && id == descriptor;

    // ===== t6zm 005afdd0: Actor_SetOrientMode (ECX actor, EDX mode) =====
    void Actor_SetOrientMode(uint actor, int mode)
    {
        uint sentient = mem.U32(actor + 8);
        mem.I32(actor + 0x1b4) = sentient != 0 && mem.U16(sentient + 0x38) != 0 ? 1 : mode;   // syncedMeleeEnt -> DONT_CHANGE
    }

    // ===== t6zm 0062df40: Actor_ClearMoveHistory (ECX) =====
    void Actor_ClearMoveHistory(uint actor)
    {
        mem.Clear(actor + 0xba4, 0x50);
        mem.I32(actor + 0xb9c) = 0;
    }

    // ===== t6zm 00628560: Actor_ClearPileUp (ECX) =====
    void Actor_ClearPileUp(uint actor)
    {
        mem.U32(actor + 0x97c) = 0;
        mem.U32(actor + 0x980) = 0;
    }

    // ===== t6zm 006bb690: Actor_GetTargetEntityRef (ECX): g_entities[targetEnt - 1] or 0 =====
    uint Actor_TargetEntity(uint actor)
    {
        ushort target = mem.U16(mem.U32(actor + 8) + 0x3c);
        return target == 0 ? 0 : T6GameMemory.Ent(target - 1);
    }

    // ===== t6zm 004259c0: Actor_PointAt (ECX a, EDX b): within 80 units vertically and 2 horizontally =====
    static bool Actor_PointAt(Vector3 a, Vector3 b)
    {
        float z = a.Z - b.Z;
        if (z * z > 6400f) return false;
        float x = b.X - a.X, y = b.Y - a.Y;
        return 4f >= y * y + x * x;
    }

    // ===== t6zm 004730c0: Actor_CheckCollisions (ECX) =====
    // Without a close entity: the first live actor within 30 units (80 vertically) becomes the close entity; while
    // cowering or standing on its claimed node only actors that hit a sentient count.
    void Actor_CheckCollisions(uint actor)
    {
        if (mem.U16(actor + 0x9b0) != 0) return;
        Vector3 origin = ActorOrigin(actor);
        bool onlyHitting = Actor_IsSpeciesAnimScript(actor, mem.U32(actor + 0x508), AnimScriptGrenadeCower);
        if (!onlyHitting)
        {
            uint claimed = mem.U32(mem.U32(actor + 8) + 0x64);
            if (claimed != 0)
            {
                float z = origin.Z - Database.Memory.F32(claimed + 0x20);
                if (!(z * z > 6400f))
                {
                    float x = mem.F32(actor + 0x998) - origin.X, y = mem.F32(actor + 0x99c) - origin.Y;
                    onlyHitting = 225f >= y * y + x * x;
                }
            }
        }
        uint actors = LevelU32(GL.level_locals_t.actors);
        for (uint i = 0; i < GameObjectCount; ++i)
        {
            uint other = actors + i * ActorSize;
            if ((mem.U8(other) & 1) == 0 || other == actor) continue;
            if (onlyHitting && mem.U32(T6GameMemory.Ent(mem.I32(other + 0x1c84)) + GL.gentity_t.sentient) == 0) continue;
            Vector3 o = AIPhys_ReadVector(mem.U32(mem.U32(other + 8)) + GE.r_currentOrigin);
            float z = o.Z - origin.Z;
            if (z * z > 6400f) continue;
            float x = origin.X - o.X, y = origin.Y - o.Y;
            if (!(900f >= y * y + x * x)) continue;
            EntHandle_SetEnt(actor + 0x9b0, mem.U32(other + 4));                               // 004731f5 005ab590
            return;
        }
    }

    // ===== t6zm 004e1830: Actor_AnimTryRun (ECX) =====
    void Actor_AnimTryRun(uint actor)
    {
        int species = mem.I32(actor + 0xc);
        if (mem.U16(actor + 0x9b0) == 0)
        {
            int end = mem.I32(actor + 0x930);                                                   // Path.iPathEndTime
            if (end != 0 && end - level_time <= 200)
                Actor_SetAnimScript(actor, Actor_SpeciesAnimScript(species, AnimScriptStop), 1, 1);
            else
                Actor_SetAnimScript(actor, Actor_SpeciesAnimScript(species, AnimScriptMove), 3, 1);
        }
        else
        {
            float vx = mem.F32(actor + 0x1b9c), vy = mem.F32(actor + 0x1ba0);
            if (1f > vy * vy + vx * vx)
                Actor_SetAnimScript(actor, Actor_SpeciesAnimScript(species, AnimScriptStop), 1, 1);
            else
                Actor_SetAnimScript(actor, Actor_SpeciesAnimScript(species, AnimScriptMove), 2, 1);
        }
        mem.U8(actor + 0x524) = 0;                                                              // anim.bUseGoalWeight
    }

    // ===== t6zm 006267b0: Actor_AnimTryWalk (ECX) =====
    void Actor_AnimTryWalk(uint actor)
    {
        int species = mem.I32(actor + 0xc);
        if (mem.U16(actor + 0x9b0) == 0)
        {
            int end = mem.I32(actor + 0x930);
            if (end != 0 && end - level_time < 200)
                Actor_SetAnimScript(actor, Actor_SpeciesAnimScript(species, AnimScriptStop), 1, 1);
            else
                Actor_SetAnimScript(actor, Actor_SpeciesAnimScript(species, AnimScriptMove), 2, 1);
        }
        else
        {
            float vx = mem.F32(actor + 0x1b9c), vy = mem.F32(actor + 0x1ba0);
            if (1f > vy * vy + vx * vx)
                Actor_SetAnimScript(actor, Actor_SpeciesAnimScript(species, AnimScriptStop), 1, 1);
            else
                Actor_SetAnimScript(actor, Actor_SpeciesAnimScript(species, AnimScriptMove), 2, 1);
        }
        mem.U8(actor + 0x524) = 0;
    }

    // ===== t6zm 006ab850: Actor_AnimStop (ECX actor, EDX script) =====
    void Actor_AnimStop(uint actor, uint script)
    {
        Actor_CheckCollisions(actor);                                                           // 006ab856 004730c0
        if (mem.U16(actor + 0x9b0) == 0)
            Actor_SetAnimScript(actor, script, 0, 1);
        else
        {
            float vx = mem.F32(actor + 0x1b9c), vy = mem.F32(actor + 0x1ba0);
            if (1f > vy * vy + vx * vx)
                Actor_SetAnimScript(actor, script, 1, 1);
            else
                Actor_SetAnimScript(actor, Actor_SpeciesAnimScript(mem.I32(actor + 0xc), AnimScriptMove), 2, 1);
        }
        mem.U8(actor + 0x524) = 0;
    }

    // ===== t6zm 004ef650: Actor_AnimCombat (ECX) =====
    void Actor_AnimCombat(uint actor)
    {
        Actor_CheckCollisions(actor);                                                           // 004ef653 004730c0
        Actor_ClearPileUp(actor);                                                               // 004ef65a 00628560
        mem.U8(actor + 0x524) = 0;
        if (mem.U8(actor + 0xb8f) != 0 && mem.I32(actor + 0x9bc) + 2000 <= level_time)          // goal.fixedNode, combat.exposedStartTime
            mem.I32(actor + 0x9bc) = level_time;
        uint combat = Actor_SpeciesAnimScript(mem.I32(actor + 0xc), AnimScriptCombat);
        Actor_SetAnimScript(actor, combat, 0, mem.U16(actor + 0x9b0) == 0 ? 4 : 1);          // AI_ANIM_USE_BOTH_DELTAS / MOVE_CODE
    }

    // ===== t6zm 004fff80: Actor_CanSeeSentientRecently (ECX actor, EDX sentient, latency) =====
    bool Actor_CanSeeSentientRecently(uint actor, uint sentient, int latency)
    {
        uint info = Actor_SentientInfo(actor, sentient);
        int checkTime = mem.I32(info + 4);
        if (checkTime != 0 && checkTime + latency >= level_time)
        {
            int seen = mem.I32(info + 8);
            return seen != 0 && seen + latency >= level_time;
        }
        uint ent = mem.U32(sentient);
        float fov = mem.I32(actor + 0xa50) != 0 && (ent == 0 || Actor_TargetEntity(actor) != ent)
            ? mem.F32(actor + 0x4c4) : mem.F32(actor + 0x3fc);                                  // sight.fovDotBusy / fovDot
        return Actor_CanSeeEntityEx(actor, ent, fov, mem.F32(actor + 0x400));                   // 00500028 005c4ed0
    }

    // ===== t6zm 00633260: Actor_RecentlySeeEnemy (ECX) =====
    bool Actor_RecentlySeeEnemy(uint actor)
    {
        uint target = Actor_GetTargetSentient(actor);
        return target != 0 ? Actor_CanSeeSentientRecently(actor, target, 5000) : Actor_CanSeeEnemy(actor);
    }

    // ===== t6zm 006e5070: Actor_AnimStopOrCombat (ECX) =====
    void Actor_AnimStopOrCombat(uint actor)
    {
        int species = mem.I32(actor + 0xc);
        if (Actor_TargetEntity(actor) != 0 && Actor_RecentlySeeEnemy(actor) &&
            species is not (0 or 3) && species != 1)                                            // 004d52a0 IsDog, 004f9830 IsBigDog
            Actor_AnimStop(actor, Actor_SpeciesAnimScript(species, AnimScriptCombat));
        else
            Actor_AnimStop(actor, Actor_SpeciesAnimScript(species, AnimScriptStop));
    }

    // ===== t6zm 006de340: Actor_MoveAlongPathWithTeam(actor, moveMode, useInterval, allowGoalPileUp) =====
    void Actor_MoveAlongPathWithTeam(uint actor, int moveMode, bool useInterval, bool allowGoalPileUp)
    {
        bool run;
        if (moveMode == 3 || mem.I32(actor + 0x2b0) != 0) run = true;
        else
        {
            float walk = mem.U8(actor + 0x1aa) != 0 ? mem.F32(actor + 0x538) : mem.F32(actor + 0x534);
            Vector3 d = ActorOrigin(actor) - AIPhys_ReadVector(actor + 0x8d0);
            run = d.Y * d.Y + d.X * d.X + d.Z * d.Z > walk * walk;
        }
        bool moving = mem.U8(actor + 0x520) > 1;                                                // 0054dc10
        int status;
        if (moving && mem.I32(actor + 0x528) == 7)
        {
            moving = false;
            status = AiTeamMoveTravel;
        }
        else
        {
            if (!moving)
            {
                uint level = mem.U32(actor + 0x40);
                mem.I32(actor + 0x528) = 1;                                                     // AI_ANIM_MOVE_CODE
                mem.U8(actor + 0x520) = 0;
                if (level < 6 && mem.I32(actor + 0x14 + level * 4) != 11)                       // eState[level + 1] != AIS_NEGOTIATION
                {
                    mem.F32(actor + 0x9a4) = 0f;                                                // navigation.prevMoveDir
                    mem.F32(actor + 0x9a8) = 0f;
                }
            }
            status = Actor_GetTeamMoveStatus(actor, useInterval, allowGoalPileUp, moving);       // 006de436 0090b4a0
        }
        if (status == AiTeamMoveWait)
        {
            Actor_AnimStopOrCombat(actor);                                                      // 006de4ab 006e5070
            mem.I32(actor + 0x2b0) = 0;
            return;
        }
        if (status == AiTeamMoveTravel && run) Actor_AnimTryRun(actor);                         // 006de4c7 004e1830
        else if (status is AiTeamMoveTravel or AiTeamMoveSlowDown) Actor_AnimTryWalk(actor);   // 006de448 006267b0
        else return;
        if ((mem.U8(actor + 0xb8c) != 0 && moving) || mem.I32(actor + 0x2ac) != 0)
            mem.I32(actor + 0x2ac) = 0;
        if (!moving && mem.U8(actor + 0x520) > 1)
        {
            Actor_ClearMoveHistory(actor);
            mem.F32(actor + 0x194) = 0f;                                                        // orientation.yawVeloc
            mem.U32(mem.U32(actor + 4) + GE.flags) &= 0xe7ffffff;
            mem.I32(actor + 0x930) = 0;
        }
    }

    // ===== t6zm 006c23a6..006c23b9: the exposed combat substate's move to goal =====
    void Actor_Exposed_MoveToGoal(uint actor)
    {
        Actor_SetOrientMode(actor, 4);                                                          // AI_ORIENT_TO_ENEMY_OR_MOTION
        Actor_MoveAlongPathWithTeam(actor, -1, true, true);
    }

    // ===== t6zm 00473600: Actor_IsAtGoal (ECX) =====
    bool Actor_IsAtGoal(uint actor)
    {
        uint goal = actor + ActorCodeGoal;
        if (!Actor_PointAtGoal(mem.U32(actor + 4) + GE.r_currentOrigin, goal)) return false;
        uint claimed = mem.U32(mem.U32(actor + 8) + 0x64);
        if (!Actor_HasPathLength(actor))
        {
            if (claimed == 0) return true;
            if (Actor_KeepClaimedNode(actor)) return true;                                      // 0062d9a0
            Vector3 origin = ActorOrigin(actor), node = PathNodeOrigin(claimed);
            float z = origin.Z - node.Z;
            if (z * z > 6400f) return false;
            float x = node.X - origin.X, y = node.Y - origin.Y;
            return 225f >= y * y + x * x;
        }
        if (!Actor_PointAtGoalV(AIPhys_ReadVector(actor + 0x8d0), goal)) return false;
        if (mem.U32(mem.U32(actor + 8) + 0x64) == 0) return true;
        if (Actor_KeepClaimedNode(actor)) return true;
        return Actor_PointAt(ActorOrigin(actor), PathNodeOrigin(mem.U32(mem.U32(actor + 8) + 0x64)));
    }

    // ===== t6zm 008fe030: Actor_Exposed_CheckLockGoal (actor @ESI) =====
    void Actor_Exposed_CheckLockGoal(uint actor)
    {
        if (mem.U8(actor + 0x9d8) != 0) return;
        int mode = mem.I32(actor + 0x528);
        if (mode is 1 or 3) return;
        if (level_time < mem.I32(actor + 0x990) + 1000) return;                                 // navigation.mayMoveTime
        if (Actor_KeepClaimedNode(actor)) return;
        float radius = mem.F32(actor + 0xb4c) - 30f;                                            // bdaf44
        if (radius > 0f)
        {
            Vector3 origin = ActorOrigin(actor);
            float x = mem.F32(actor + 0xb34) - origin.X, y = mem.F32(actor + 0xb38) - origin.Y;
            if (radius * radius > y * y + x * x) return;
        }
        mem.U8(actor + 0x520) = 0;
        mem.I32(actor + 0x528) = 1;
    }

    // ===== t6zm 008fe510: Actor_Exposed_NonCombat_Anim (actor @ESI) =====
    void Actor_Exposed_NonCombat_Anim(uint actor)
    {
        if (Actor_TargetEntity(actor) != 0) Actor_AnimCombat(actor);
        else Actor_AnimStop(actor, Actor_SpeciesAnimScript(mem.I32(actor + 0xc), AnimScriptStop));
        Actor_SetOrientMode(actor, 3);                                                          // AI_ORIENT_TO_ENEMY
    }

    // ===== t6zm 008fe4d0: Actor_Exposed_IsShortMove (actor @ESI) =====
    bool Actor_Exposed_IsShortMove(uint actor) =>
        Actor_HasPathLength(actor) && level_time - mem.I32(actor + 0x914) < 2000 &&
        !Path_DistanceGreaterThan(actor + 0x540, 60f);                                          // c62678

    // ===== t6zm 008fe550: Actor_Exposed_NonCombat_Think (actor @EAX) =====
    void Actor_Exposed_NonCombat_Think(uint actor)
    {
        uint claimed = mem.U32(mem.U32(actor + 8) + 0x64);
        Actor_FindPathToGoal(actor);                                                            // 008fe55c 006d31c0
        bool coverNode = claimed != 0 && (Database.Memory.U32(claimed + 4) & 0x8000) != 0;
        if (Actor_HasPathLength(actor))
        {
            Actor_MoveAlongPathWithTeam(actor, -1, true, true);                                // 008fe582 006de340
            int mode = DvarInt("ai_moveOrientMode");
            if (mode == 0)
                mode = coverNode && Actor_Exposed_IsShortMove(actor) && mem.I32(actor + 0x2b0) == 0 ? 6 : 2;
            if (!Actor_IsAtGoal(actor) || coverNode) Actor_SetOrientMode(actor, mode);
            else Actor_SetOrientMode(actor, 4);
            return;
        }
        if (!Actor_IsAtGoal(actor))
        {
            Actor_Exposed_NonCombat_Anim(actor);
            return;
        }
        if (coverNode)
        {
            Actor_AnimStop(actor, Actor_SpeciesAnimScript(mem.I32(actor + 0xc), AnimScriptStop));
            Actor_SetOrientMode(actor, 6);                                                      // AI_ORIENT_TO_GOAL
            return;
        }
        Actor_Exposed_CheckLockGoal(actor);                                                     // 008fe682 008fe030
        Actor_Exposed_NonCombat_Anim(actor);                                                    // 008fe687 008fe510
    }

    // ===== t6zm 008fe0e0: Actor_Exposed_Combat (actor @EAX) =====
    void Actor_Exposed_Combat(uint actor)
    {
        Actor_AnimCombat(actor);                                                                // 008fe0e6 004ef650
        uint target = Actor_GetTargetSentient(actor);                                           // 008fe0ed 004ced90
        if (Actor_IsAtGoal(actor) && target != 0)
        {
            Actor_Exposed_CheckLockGoal(actor);                                                 // 008fe103 008fe030
            int seen = mem.I32(Actor_SentientInfo(actor, target) + 8);
            if (seen == 0 || level_time - seen >= 10000)
            {
                uint claimed = mem.U32(mem.U32(actor + 8) + 0x64);
                if (claimed != 0 && (Database.Memory.U32(claimed + 4) & 0x8000) != 0)
                {
                    Actor_SetOrientMode(actor, 6);
                    return;
                }
            }
        }
        Actor_SetOrientMode(actor, 3);
    }

    // ===== t6zm 004b5850: Actor_PostThink (ECX) =====
    void Actor_PostThink(uint actor)
    {
        using (T6Profile.Scope(T6ProfileScopes.ActorThinkStatePostthinkOrigin)) Actor_UpdateOriginAndAngles(actor);   // 004b5853 005ff9a0
        using (T6Profile.Scope(T6ProfileScopes.ActorThinkStatePostthinkAnim)) BG_Actor_UpdateAnimationState(-1, mem.U32(actor + 4));   // 004b5885 00507260
        if (mem.I32(actor + 0x528) != 1)
        {
            _ = DvarInt("ai_showPaths");                                                        // 004b589d: the debug path draw (a31510) is a dev overlay
            if (Actor_HasPathLength(actor))
                Path_UpdateLookahead_NonCodeMove(actor + 0x540, AIPhys_ReadVector(mem.U32(actor + 8) + 0x18),
                    ActorOrigin(actor));                                                        // 004b58e8 005c0830
        }
        using (T6Profile.Scope(T6ProfileScopes.ActorThinkStatePostthinkNodeclaim))
        {
            Actor_CheckNodeClaim(actor);                                                        // 004b58f0 00606880
            Actor_CheckClearNodeClaimCloseEnt(actor);                                           // 004b58f5 008f9f50
        }
    }
}
