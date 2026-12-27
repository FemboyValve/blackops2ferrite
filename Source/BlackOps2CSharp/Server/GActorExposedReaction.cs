using T6.Content.Gsc;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    uint zombieReactionAnimationDescriptor;

    // ZM00451620 uses species table+0xa8. The original species2 descriptor
    //023ff570 starts empty and00845bd0's ten loads leave this slot untouched.
    // Keep its stable identity separate from other empty animation descriptors.
    uint Actor_ZombieReactionAnimationDescriptor()
    {
        if (zombieReactionAnimationDescriptor == 0)
            zombieReactionAnimationDescriptor = Actor_SpeciesAnimScript(2, 0xa8);                // g_animScriptTable[2]->react (empty)
        return zombieReactionAnimationDescriptor;
    }

    // Actual ZM00654010 ->00420a70: nonzero handle and type != DEAD_THREAD.
    bool Actor_IsAnimScriptAlive(uint actor)
    {
        ushort thread = mem.U16(actor + 0x504);
        return thread != 0 &&
            (inst.gScrVarGlob.objectVariableValue[thread].w & VarType.VAR_MASK) != VarType.VAR_DEAD_THREAD;
    }

    // Whole species2 reaction substate. It does not supply Think/PostThink.
    void Actor_ZombieExposedReaction(uint actor)
    {
        if (mem.I32(actor + 0xc) != 2)
            throw Trap(0x00451620, "Actor_Exposed_Reaction: species descriptor is not ported");
        Actor_SetAnimScript(actor, Actor_ZombieReactionAnimationDescriptor(), 0, 4);
        Actor_ExposedReactionAfterAnimation(actor);
    }

    void Actor_ExposedReactionAfterAnimation(uint actor)
    {
        uint sentient = mem.U32(actor + 8);
        // Original005afdd0 chooses DONT_CHANGE during synced melee.
        mem.I32(actor + 0x1b4) = sentient != 0 && mem.U16(sentient + 0x38) != 0 ? 1 : 3;
        if (!Actor_IsAnimScriptAlive(actor) || Actor_GetTargetEntity(actor) == 0)
            mem.U8(actor + 0xa4c) = 0;
    }
}
