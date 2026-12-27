namespace T6.Game;

internal sealed partial class T6ServerGame
{
    // ZM004cb0b0 ->0061a7e0: path_t.nodeCount is a signed short.
    bool Actor_HasPath(uint actor) => mem.I16(actor + 0x8c0) > 0;

    // Whole ZM005834d0. Trim state is reset even when movement cannot start.
    // This consumes a real existing path; it does not fabricate one or move.
    bool Actor_ExposedStartReacquireMove(uint actor)
    {
        mem.U32(actor + 0x954) = mem.U32(actor + 0x958) = 0;
        if (Actor_GetTargetEntity(actor) == 0) return false;
        uint depth = Actor_StateDepth(actor);
        if (mem.I32(actor + 0x10 + depth * 4) != 1 || !Actor_HasPath(actor)) return false;
        Actor_SetSubState(actor, 102);
        return true;
    }

    // ZM0060acb0. Zero is never recent; signed subtraction deliberately wraps.
    bool Actor_IsEnemyKnown(uint actor)
    {
        uint target = Actor_GetTargetSentient(actor);
        if (target == 0) return false;
        int known = mem.I32(Actor_SentientInfo(actor, target) + 0x10);
        return known != 0 && unchecked(level_time - known) < 10000;
    }

    // ZM00572800. A non-sentient target uses the real entity sight owner.
    bool Actor_IsEnemySeen(uint actor)
    {
        uint target = Actor_GetTargetSentient(actor);
        if (target != 0)
        {
            int seen = mem.I32(Actor_SentientInfo(actor, target) + 8);
            return seen != 0 && unchecked(level_time - seen) < 10000;
        }
        uint entity = Actor_GetTargetEntity(actor);
        return entity != 0 && Actor_CanSeeEntityEx(actor, entity,
            Actor_EntityFovDot(actor, entity), mem.F32(actor + 0x400));
    }

    // ZM004e1440 ->00638900. This is current visibility, distinct from the
    // ten-second last-seen test above; expiry equality retains the cache.
    bool Actor_CanSeeEnemy(uint actor)
    {
        uint target = Actor_GetTargetSentient(actor);
        if (target != 0) return Actor_CanSeeSentient(actor, target,
            Math.Max(mem.I32(actor + 0x4c8), 250));
        uint entity = Actor_GetTargetEntity(actor);
        return entity != 0 && Actor_CanSeeEntityEx(actor, entity,
            Actor_EntityFovDot(actor, entity), mem.F32(actor + 0x400));
    }

    // ZM008fe370 species2 decision policy. Does not execute a substate or
    // complete Think. Mature-path reacquisition still requires008fe260's
    // shooting/goal/node/protected-target contracts before any decision writes.
    void Actor_ZombieExposedDecide(uint actor)
    {
        if (mem.I32(actor + 0xc) != 2)
            throw Trap(0x008fe370, "Actor_Exposed_Decide: non-zombie species policy is not ported");
        uint depth = Actor_StateDepth(actor);
        if (Actor_GetTargetEntity(actor) == 0)
        {
            Actor_SetSubState(actor, 101);
            return;
        }
        int substate = mem.I32(actor + 0x28 + depth * 4);
        switch (substate)
        {
            case 101:
                if (Actor_IsEnemyKnown(actor) || Actor_IsEnemySeen(actor)) Actor_SetSubState(actor, 100);
                return;
            case 102:
                if (!Actor_HasPath(actor) && Actor_CanSeeEnemy(actor))
                {
                    mem.I32(actor + 0x9bc) = level_time;
                    Actor_SetSubState(actor, 100);
                    return;
                }
                if (Actor_HasPath(actor))
                {
                    if (unchecked(level_time - mem.I32(actor + 0x914)) < 1000) return;
                    throw Trap(0x008fe260, "Actor_Exposed_Decide: mature path requires real shooting and reacquisition owners");
                }
                mem.I32(actor + 0x9bc) = level_time;
                Actor_SetSubState(actor, 100);
                return;
            case 103:
                if (!Actor_HasPath(actor)) Actor_SetSubState(actor, 100);
                return;
            case 104:
                // Preflight unsupported non-sentient sight before the first
                // SetSubState, preserving the original supported store order.
                if (Actor_GetTargetSentient(actor) == 0)
                    throw Trap(0x00572800, "Actor_Exposed_Decide: flashbanged decision requires non-sentient sight transaction preflight");
                _ = Actor_SentientInfo(actor, Actor_GetTargetSentient(actor));
                if (mem.U32(actor + 0xb08) == 0) Actor_SetSubState(actor, 101);
                if (Actor_IsEnemySeen(actor)) Actor_SetSubState(actor, 100);
                return;
            case 105:
                Actor_SetSubState(actor, 100);
                return;
            default:
                return; // original100 and out-of-table states retain the substate
        }
    }
}
