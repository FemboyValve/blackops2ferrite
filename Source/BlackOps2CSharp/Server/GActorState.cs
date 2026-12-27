using T6.Content.Gsc;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    // ZM00c7dc60, indexed by previous command * 4 + latest command.
    // -1 retains both commands; 0 removes the pair; 1/3 replace the pair.
    static readonly int[] ActorTransitionReduction =
        [-1, -1, -1, -1, -1, 1, -1, 3, -1, 1, -1, 0, -1, -1, 1, -1];
    const uint ActorStateStackCapacity = 6, ActorTransitionCapacity = 13;

    uint Actor_StateDepth(uint actor)
    {
        uint depth = mem.U32(actor + 0x40);
        if (depth >= ActorStateStackCapacity)
            throw Trap(0x0067cfb0, "Actor state stack exceeds its six-slot native record");
        return depth;
    }

    void Actor_SetSubState(uint actor, int substate) =>
        mem.I32(actor + 0x28 + Actor_StateDepth(actor) * 4) = substate;

    // ZM0090a360. The physics-disabled arm keeps the FIRST transition;
    // it does not replace it with the last one or clear the entire queue.
    void Actor_SimplifyStateTransitions(uint actor)
    {
        uint count = mem.U32(actor + 0xb4);
        if (count > ActorTransitionCapacity)
            throw Trap(0x0090a360, "Actor state transition queue exceeds its native record");
        for (uint i = 0; i < count; ++i)
            if (mem.U32(actor + 0x4c + i * 8) > 3)
                throw Trap(0x0090a360, "Actor state transition has an invalid reduction-table command");
        while (count >= 2)
        {
            if (mem.I32(actor + 0x1bc8) == 0)
            {
                mem.U32(actor + 0xb4) = 1;
                return;
            }
            uint previous = actor + 0x4c + (count - 2) * 8;
            int reduction = ActorTransitionReduction[mem.I32(previous) * 4 + mem.I32(previous + 8)];
            if (reduction == -1) return;
            if (reduction == 0) count -= 2;
            else
            {
                mem.I32(previous) = reduction;
                mem.U32(previous + 4) = mem.U32(previous + 12);
                --count;
            }
            mem.U32(actor + 0xb4) = count;
        }
    }

    // ZM0040b0c0 ->0090a360 ->004041c0. This owner queues a state;
    // it never silently treats an unsupported Start/Think callback as success.
    void Actor_SetState(uint actor, int state)
    {
        uint count = mem.U32(actor + 0xb4), simulatedDepth = mem.U32(actor + 0xd0);
        if (count >= ActorTransitionCapacity || simulatedDepth >= ActorStateStackCapacity)
            throw Trap(0x0040b0c0, "Actor_SetState: transition or simulated stack exceeds the native record");
        for (uint i = 0; i < count; ++i)
            if (mem.U32(actor + 0x4c + i * 8) > 3)
                throw Trap(0x0040b0c0, "Actor_SetState: existing transition has an invalid command");
        mem.I32(actor + 0x4c + count * 8) = 1;
        mem.I32(actor + 0x50 + count * 8) = state;
        mem.U32(actor + 0xb4) = count + 1;
        Actor_SimplifyStateTransitions(actor);
        mem.I32(actor + 0xb8 + simulatedDepth * 4) = state;
        mem.I32(actor + 0x2b0) = mem.I32(actor + 0x2ac) = 0;
    }

    // State1 Finish slot00c7cacc=005b6190. Suspend00607570 delegates to
    // the current state's real Finish; other states still need their owners.
    void Actor_ZombieExposedFinish(uint actor)
    {
        mem.U8(actor + 0xa4c) = 0;
        if (mem.I32(actor + 0x198) == 0) return;
        mem.U16(actor + 0x229) = 0;
        mem.F32(actor + 0x238) = 0;
    }

    // ===== AIFuncTable d663e4[species][state] (t6zm; species 0 dog, 1 bigdog, 2 zombie, 3 zombiedog): Start +0, Finish +4, Suspend +8, Resume +c =====
    // Species 2 rows: 1 exposed (586660 / 5b6190 / 607570 / 40b3c0), 4 badplace flee (5f7580 / 591560 / 607570 /
    // 6aef30), 6 death (431340 / 591560 / ...), 7 pain (412c60 / 6993f0 / ...), 9 scripted (628330 / 5e12b0 / ...),
    // 10 custom anim (591280 / 591560 / ...), 11 negotiation (532380 / 591560 / ...).
    // Species 0 / 1 / 3 rows: 1 exposed (Actor_BigDog_Exposed_Start / Actor_BigDog_Exposed_Finish / Finish / Generic_Resume),
    // 4 badplace flee, 6 death, 7 pain, 11 negotiation share the same Start/Finish/Suspend/Resume callbacks as species 2.
    bool Actor_StateStart(uint actor, int state, int previous)
    {
        int species = mem.I32(actor + 0xc);
        if (species is < 0 or > 3)
            throw Trap(0x00d663e4, $"AIFuncTable: species {species} state callbacks are not ported");
        if (species == 2)
        {
            switch (state)
            {
                case 1: Actor_ZombieExposedStart(actor); return true;                              // 00586660
                case 4: return Actor_BadPlace_Flee_Start(actor);                                   // 005f7580 (server 007940e0)
                case 6: return Actor_Zombie_Death_Start(actor, previous);                          // 00431340
                case 7: return Actor_Zombie_Pain_Start(actor, previous);                           // 00412c60
                case 9: Actor_ZombieScriptedStart(actor); return true;                             // 00628330 -> 005b1770
                case 10:                                                                            // 00591280 -> 0041cb00
                    GscVm.Scr_NotifyNum(inst, mem.I32(mem.U32(actor + 4) + GE.s_number), 0, scr_const["begin_custom_anim"], 0);
                    return true;
                case 11: return Actor_Zombie_Negotiation_Start(actor);                             // 00532380
            }
            throw Trap(0x00d663e4, $"AIFuncTable[2][{state}].pfnStart is not ported");
        }
        switch (state)
        {
            case 1: return Actor_BigDog_Exposed_Start(actor);                                      // server 007948b0
            case 4: return Actor_BadPlace_Flee_Start(actor);                                       // server 007940e0
            case 6: return Actor_Zombie_Death_Start(actor, previous);                              // Actor_Death_Start
            case 7: return Actor_Zombie_Pain_Start(actor, previous);                               // Actor_Pain_Start
            case 11: return Actor_Zombie_Negotiation_Start(actor);                                 // Actor_Negotiation_Start
        }
        throw Trap(0x00d663e4, $"AIFuncTable[{species}][{state}].pfnStart is not ported");
    }

    void Actor_StateFinish(uint actor, int state, int next)
    {
        int species = mem.I32(actor + 0xc);
        if (species is < 0 or > 3)
            throw Trap(0x00d663e4, $"AIFuncTable: species {species} state callbacks are not ported");
        if (species == 2)
        {
            switch (state)
            {
                case 1: Actor_ZombieExposedFinish(actor); return;                                  // 005b6190
                case 9:                                                                             // 005e12b0 -> 0062a790
                {
                    uint entity = mem.U32(actor + 4);
                    mem.U32(entity + 8) &= ~2u;
                    G_FreeScriptedAnimation(entity);
                    return;
                }
                case 4: case 6: case 10: case 11: return;                                          // 00591560
                case 7: Actor_Zombie_Pain_Finish(actor, next); return;                             // 006993f0
            }
            throw Trap(0x00d663e4, $"AIFuncTable[2][{state}].pfnFinish is not ported");
        }
        switch (state)
        {
            case 1: Actor_BigDog_Exposed_Finish(actor); return;                                    // server 007948e0
            case 4: case 6: case 11: return;                                                       // bare RET
            case 7: Actor_Zombie_Pain_Finish(actor, next); return;                                 // Actor_Pain_Finish
        }
        throw Trap(0x00d663e4, $"AIFuncTable[{species}][{state}].pfnFinish is not ported");
    }

    // ===== server 007948b0: Actor_BigDog_Exposed_Start (species 0, 1, 3) =====
    bool Actor_BigDog_Exposed_Start(uint actor)
    {
        mem.U8(actor + 0x229) = 1;                                                              // ProneInfo.orientPitch
        mem.U8(actor + 0x22a) = 1;                                                              // ProneInfo.prone
        mem.I32(actor + 0x22c) = level_time;                                                    // ProneInfo.iProneTime
        mem.I32(actor + 0x230) = 500;                                                           // ProneInfo.iProneTrans
        mem.I32(actor + 0x28 + Actor_StateDepth(actor) * 4) = 100;                              // STATE_EXPOSED_COMBAT
        return true;
    }

    // ===== server 007948e0: Actor_BigDog_Exposed_Finish (species 0, 1, 3) =====
    void Actor_BigDog_Exposed_Finish(uint actor)
    {
        mem.U8(actor + 0x229) = 0;                                                              // ProneInfo.orientPitch
        mem.U8(actor + 0x22a) = 0;                                                              // ProneInfo.prone
        mem.F32(actor + 0x238) = 0f;                                                            // ProneInfo.fTorsoPitch
    }

    // ===== t6zm 005f7580 (server 007940e0): Actor_BadPlace_Flee_Start =====
    bool Actor_BadPlace_Flee_Start(uint actor)
    {
        if (!Actor_BadPlace_AttemptEscape(actor))
            mem.I32(actor + 0x9b4) = 0;                                                         // navigation.aiBadPlace = AI_BADPLACE_NONE
        return true;
    }

    void Actor_StateSuspend(uint actor, int current, int next) => Actor_StateFinish(actor, current, next);   // 00607570

    bool Actor_StateResume(uint actor, int state, int old)
    {
        if (mem.I32(actor + 0xc) == 2 && state == 1) return Actor_ZombieExposedResume(actor, old);   // 0040b3c0
        return Actor_StateStart(actor, state, old);                                             // 006aef30
    }

    // ===== t6zm 0090a2c0: Actor_ResumePopedState (actor @ESI, old state @EDX) =====
    void Actor_ResumePopedState(uint actor, int old)
    {
        while (true)
        {
            uint level = mem.U32(actor + 0x40);
            if (level == 0)
            {
                mem.I32(actor + 0x44) = level_time;
                mem.I32(actor + 0x10) = 1;
                Actor_StateStart(actor, 1, 1);                                                  // 0090a34f [table + 0x20]
                return;
            }
            mem.U32(actor + 0x40) = --level;
            if (Actor_StateResume(actor, mem.I32(actor + 0x10 + level * 4), old)) return;
            int next = level != 0 ? mem.I32(actor + 0xc + level * 4) : 1;
            Actor_StateFinish(actor, mem.I32(actor + 0x10 + level * 4), next);
            old = mem.I32(actor + 0x10 + level * 4);
        }
    }

    // ===== t6zm 0067cfb0: Actor_ThinkStateTransitions (ECX) =====
    void Actor_ThinkStateTransitions(uint actor)
    {
        if (mem.U32(actor + 0xb4) > ActorTransitionCapacity)
            throw Trap(0x0067cfb0, "Actor_ThinkStateTransitions: transition queue exceeds the native record");
        for (uint i = 0; i < mem.U32(actor + 0xb4); ++i)
        {
            int command = mem.I32(actor + 0x4c + i * 8), target = mem.I32(actor + 0x50 + i * 8);
            uint level = Actor_StateDepth(actor);
            int current = mem.I32(actor + 0x10 + level * 4);
            if (command == 1)
            {
                Actor_StateFinish(actor, current, target);                                      // 0067d097 [+4]
                level = mem.U32(actor + 0x40);
                if (level == 0) mem.I32(actor + 0x44) = level_time;
                mem.I32(actor + 0x10 + level * 4) = target;
                if (!Actor_StateStart(actor, target, mem.I32(actor + 0x10 + mem.U32(actor + 0x40) * 4)))
                {
                    level = mem.U32(actor + 0x40);
                    if (level == 0) mem.I32(actor + 0x44) = level_time;
                    mem.I32(actor + 0x10 + level * 4) = 1;
                    Actor_StateStart(actor, 1, 1);                                              // 0067d0fc [table + 0x20]
                }
            }
            else if (command == 2)
            {
                Actor_StateSuspend(actor, current, target);                                     // 0067d033 [+8]
                level = ++mem.U32(actor + 0x40);
                if (level >= ActorStateStackCapacity)
                    throw Trap(0x0067d035, "Actor_ThinkStateTransitions: state stack exceeds its six-slot native record");
                mem.I32(actor + 0x10 + level * 4) = target;
                if (!Actor_StateStart(actor, target, target))
                    Actor_ResumePopedState(actor, target);                                      // 0067d071 0090a2c0
            }
            else if (command == 3)
            {
                if (level == 0)
                    throw Trap(0x0067cfe4, "Actor_ThinkStateTransitions: POP below the bottom of the state stack");
                Actor_StateFinish(actor, current, mem.I32(actor + 0xc + level * 4));            // 0067d004 [+4]
                Actor_ResumePopedState(actor, mem.I32(actor + 0x10 + mem.U32(actor + 0x40) * 4)); // 0067d00d 0090a2c0
            }
        }
        mem.U32(actor + 0xb4) = 0;
        uint depth = mem.U32(actor + 0x40);
        mem.U32(actor + 0xd0) = depth;
        for (uint i = 0; i <= depth; ++i)
            mem.U32(actor + 0xb8 + i * 4) = mem.U32(actor + 0x10 + i * 4);
    }

    void Actor_ZombieScriptedStart(uint actor) => mem.U32(mem.U32(actor + 4) + 8) |= 2;

    // ===== t6zm 0040b3c0: Actor_Exposed_Resume (ECX, old state EDX) =====
    // The exposed substate and its a08 time are kept, except that returning from pain / react (7, 8) stamps a08.
    bool Actor_ZombieExposedResume(uint actor, int old)
    {
        if (mem.I32(actor + 0x198) != 0)
        {
            mem.U16(actor + 0x229) = 0x101;
            mem.I32(actor + 0x22c) = level_time;
            mem.I32(actor + 0x230) = 500;
        }
        if (old is 7 or 8)
        {
            mem.I32(actor + 0xa08) = level_time;
            _ = DvarInt("ai_showPaths");
        }
        // 0040b410: back in the reacquire-move substate (0x66) with a target sentient: a code goal the target no longer
        // stands at ends the resume (returns false); otherwise the path to the target is found again (006cfdf0).
        if (mem.I32(actor + 0x28 + mem.U32(actor + 0x40) * 4) == 102)
        {
            uint target = Actor_GetTargetSentient(actor);                                       // 0040b41c 004ced90
            if (target != 0)
            {
                if (!Actor_PointAtGoalV(new(mem.F32(mem.U32(target) + GE.r_currentOrigin), mem.F32(mem.U32(target) + GE.r_currentOrigin + 4),
                        mem.F32(mem.U32(target) + GE.r_currentOrigin + 8)), actor + 0xb34))      // 0040b435 00566f00
                    return false;
                _ = Actor_FindPathToSentient(actor, target);                                    // 0040b447 006cfdf0
            }
        }
        return true;
    }

    // The scripted state's push (animscriptedskiprestart).
    bool Actor_PushScriptedState(uint actor) => Actor_PushState(actor, 9);

    // ===== t6zm 004abd20: Actor_PushState (ECX actor, EDX state) =====
    // 0090a3e0 Actor_AllowedToPushState: a simulated level 1..n holding a state of the state's row of c7dca0 refuses;
    // 0090a440 Actor_PrepareToPushState: from the first simulated level holding a state of the row of c7dd08, every
    // level is popped.
    static readonly int[][] ActorPushRefusedBy = [[9, 11, 0, 0, 0], [7, 9, 11, 0, 0], [0, 0, 0, 0, 0], [11, 0, 0, 0, 0], [9, 0, 0, 0, 0]];
    static readonly int[][] ActorPushPops = [[7, 8, 10, 0, 0], [8, 10, 0, 0, 0], [7, 8, 9, 10, 11], [7, 8, 9, 10, 11], [7, 8, 9, 10, 11]];
    bool Actor_PushState(uint actor, int state)
    {
        if (state is < 7 or > 11)
            throw Trap(0x004abd20, $"Actor_PushState: state {state} is not pushable");
        uint depth = mem.U32(actor + 0xd0);
        for (uint i = 1; i <= depth; ++i)
            if (Array.IndexOf(ActorPushRefusedBy[state - 7], mem.I32(actor + 0xb8 + i * 4)) >= 0) return false;
        for (uint i = 1; i <= mem.U32(actor + 0xd0); ++i)
        {
            if (Array.IndexOf(ActorPushPops[state - 7], mem.I32(actor + 0xb8 + i * 4)) < 0) continue;
            while (i <= mem.U32(actor + 0xd0))
            {
                uint count = mem.U32(actor + 0xb4);
                if (count >= ActorTransitionCapacity)
                    throw Trap(0x0090a490, "Actor_PrepareToPushState: transition queue exceeds the native record");
                mem.I32(actor + 0x4c + count * 8) = 3;
                mem.I32(actor + 0x50 + count * 8) = 0;
                mem.U32(actor + 0xb4) = count + 1;
                Actor_SimplifyStateTransitions(actor);
                --mem.U32(actor + 0xd0);
            }
            break;
        }
        uint queued = mem.U32(actor + 0xb4);
        if (queued >= ActorTransitionCapacity || mem.U32(actor + 0xd0) + 1 >= ActorStateStackCapacity)
            throw Trap(0x004abd3d, "Actor_PushState: transition queue or simulated stack exceeds the native record");
        mem.I32(actor + 0x4c + queued * 8) = 2;
        mem.I32(actor + 0x50 + queued * 8) = state;
        mem.U32(actor + 0xb4) = queued + 1;
        Actor_SimplifyStateTransitions(actor);
        uint simulated = ++mem.U32(actor + 0xd0);
        mem.I32(actor + 0xb8 + simulated * 4) = state;
        mem.I32(actor + 0x2b0) = mem.I32(actor + 0x2ac) = 0;                                    // 004041c0
        return true;
    }

    void Actor_PopState(uint actor)
    {
        uint count = mem.U32(actor + 0xb4), depth = mem.U32(actor + 0xd0);
        if (count >= ActorTransitionCapacity || depth == 0 || depth >= ActorStateStackCapacity)
            throw Trap(0x00682590, "Actor_PopState: native queue/stack capacity exceeded");
        mem.I32(actor + 0x4c + count * 8) = 3;
        mem.I32(actor + 0x50 + count * 8) = 0;
        mem.U32(actor + 0xb4) = count + 1;
        Actor_SimplifyStateTransitions(actor);
        mem.U32(actor + 0xd0) = depth - 1;
    }
}
