using T6.Content.Gsc;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    // scr_animscript_t's three values are script handles and a string, not image
    // addresses. Descriptor identity survives Kill for the previous end callback.
    sealed record ActorAnimationScript(uint Function, uint EndFunction, ushort Name);
    readonly Dictionary<uint, ActorAnimationScript> actorAnimationDescriptors = [];
    uint nextActorAnimationDescriptor;
    uint dogFlashAnimationDescriptor;
    uint zombieFlashAnimationDescriptor;
    uint zombieDogFlashAnimationDescriptor;
    uint zombieScriptedAnimationDescriptor;

    // Genuine species2 table+c0, loaded authored zm_scripted Main in slot5.
    uint Actor_ZombieScriptedAnimationDescriptor()
    {
        uint function = g_scr_data.zombieAnim[5];
        ushort name = g_scr_data.zombieAnimName[5];
        if (function == 0 || name == 0)
            throw Trap(0x006e2230, "Actor_ScriptedAnim: authored zm_scripted descriptor has not loaded");
        if (zombieScriptedAnimationDescriptor == 0)
            zombieScriptedAnimationDescriptor = Actor_SpeciesAnimScript(2, AnimScriptScripted);
        var descriptor = Actor_AnimationDescriptor(zombieScriptedAnimationDescriptor);
        if (descriptor.Function != function || descriptor.Name != name)
            throw Trap(0x006e2230, "Actor_ScriptedAnim: script reload has not retired its descriptor owner");
        return zombieScriptedAnimationDescriptor;
    }

    // ZM00845bd0 loads zm_flashed into023ff5ac, species2 table+0xe4.
    // Its image-initial End slot is zero;00845b20 writes only Main and Name.
    // Keep descriptor identity stable, as the native same-script branch compares
    // the descriptor address rather than the currently running thread.
    uint Actor_ZombieFlashAnimationDescriptor()
    {
        uint function = g_scr_data.zombieAnim[7];
        ushort name = g_scr_data.zombieAnimName[7];
        if (function == 0 || name == 0)
            throw Trap(0x006a8d60, "Actor_Exposed_FlashBanged: authored zm_flashed descriptor has not loaded");
        if (zombieFlashAnimationDescriptor == 0)
            zombieFlashAnimationDescriptor = Actor_SpeciesAnimScript(2, AnimScriptFlashed);
        var descriptor = Actor_AnimationDescriptor(zombieFlashAnimationDescriptor);
        if (descriptor.Function != function || descriptor.Name != name)
            throw Trap(0x006a8d60, "Actor_Exposed_FlashBanged: script reload has not retired its descriptor owner");
        return zombieFlashAnimationDescriptor;
    }

    // Retail 007999d0 / t6zm 006a8d60 indexes g_animScriptTable[self->species]->flashed (slot +0xe4):
    //   species 0 (dog):        dogAnim[6] / dogAnimName[6] ("dog_flashed", t6mp 008478e0)
    //   species 2 (zombie):     zombieAnim[7] / zombieAnimName[7] ("zm_flashed", t6zm 00845bd0)
    //   species 3 (zombie_dog): zombieDogAnim[6] / zombieDogAnimName[6] ("zm_dog_flashed", t6zm 00845c80)
    uint Actor_FlashAnimationDescriptor(int species)
    {
        if (species == 2)
            return Actor_ZombieFlashAnimationDescriptor();
        if (species == 0)
        {
            uint function = g_scr_data.dogAnim[6];
            ushort name = g_scr_data.dogAnimName[6];
            if (function == 0 || name == 0)
                throw Trap(0x006a8d60, "Actor_Exposed_FlashBanged: authored dog_flashed descriptor has not loaded");
            if (dogFlashAnimationDescriptor == 0)
                dogFlashAnimationDescriptor = Actor_RegisterAnimationScript(new(function, 0, name));
            var descriptor = Actor_AnimationDescriptor(dogFlashAnimationDescriptor);
            if (descriptor.Function != function || descriptor.Name != name)
                throw Trap(0x006a8d60, "Actor_Exposed_FlashBanged: script reload has not retired its descriptor owner");
            return dogFlashAnimationDescriptor;
        }
        if (species == 3)
        {
            uint function = g_scr_data.zombieDogAnim[6];
            ushort name = g_scr_data.zombieDogAnimName[6];
            if (function == 0 || name == 0)
                throw Trap(0x006a8d60, "Actor_Exposed_FlashBanged: authored zm_dog_flashed descriptor has not loaded");
            if (zombieDogFlashAnimationDescriptor == 0)
                zombieDogFlashAnimationDescriptor = Actor_SpeciesAnimScript(3, AnimScriptFlashed);
            var descriptor = Actor_AnimationDescriptor(zombieDogFlashAnimationDescriptor);
            if (descriptor.Function != function || descriptor.Name != name)
                throw Trap(0x006a8d60, "Actor_Exposed_FlashBanged: script reload has not retired its descriptor owner");
            return zombieDogFlashAnimationDescriptor;
        }
        throw Trap(0x006a8d60, "Actor_Exposed_FlashBanged: species descriptor is not ported");
    }

    // Whole 007999d0 / ZM006a8d60. This is a substate owner, not a complete Think/PostThink.
    void Actor_ZombieExposedFlashBanged(uint actor)
    {
        uint descriptor = Actor_FlashAnimationDescriptor(mem.I32(actor + 0xc));
        Actor_SetAnimScript(actor, descriptor, 0, 4);
        //005afdd0 selects1 both for requested DONT_CHANGE and synced melee.
        mem.I32(actor + 0x1b4) = 1;
    }

    uint Actor_RegisterAnimationScript(ActorAnimationScript script)
    {
        foreach (var pair in actorAnimationDescriptors)
            if (ReferenceEquals(pair.Value, script)) return pair.Key;
        uint id = checked(++nextActorAnimationDescriptor);
        actorAnimationDescriptors.Add(id, script);
        return id;
    }

    ActorAnimationScript Actor_AnimationDescriptor(uint id) =>
        actorAnimationDescriptors.TryGetValue(id, out var script) ? script :
        throw Trap(0x006728a0, "Actor animation descriptor has no managed script owner");

    void Actor_PreflightAnimationScript(uint actor)
    {
        foreach (uint offset in new uint[] { 0x508, 0x50c })
            if (mem.U32(actor + offset) != 0) Actor_AnimationDescriptor(mem.U32(actor + offset));
        ushort thread = mem.U16(actor + 0x504);
        if (thread != 0)
        {
            int type = (int)(inst.gScrVarGlob.objectVariableValue[thread].w & VarType.VAR_MASK);
            if (type is not (VarType.VAR_THREAD or VarType.VAR_NOTIFY_THREAD or VarType.VAR_TIME_THREAD or
                VarType.VAR_CHILD_THREAD or VarType.VAR_DEAD_THREAD))
                throw Trap(0x00680c20, "Actor animation thread handle has no VM thread owner");
            if (mem.U32(actor + 4) == 0)
                throw Trap(0x00680c20, "Actor animation thread has no entity owner");
            _ = scr_const["killanimscript"];
        }
    }

    // Actual ZM00680c20: descriptor copy, notify, release, then clear. A missing
    // thread deliberately leaves the run-to override untouched.
    void Actor_KillAnimScript(uint actor)
    {
        Actor_PreflightAnimationScript(actor);
        uint current = mem.U32(actor + 0x508);
        if (current != 0)
        {
            mem.U32(actor + 0x50c) = current;
            mem.U8(actor + 0x522) = 0;
        }
        mem.U32(actor + 0x508) = 0;
        ushort thread = mem.U16(actor + 0x504);
        if (thread == 0) return;
        GscVm.Scr_NotifyNum(inst, mem.I32(mem.U32(actor + 4) + GE.s_number), 0, scr_const["killanimscript"], 0);
        GscVariable.RemoveRefToObject(inst, thread);
        mem.U16(actor + 0x504) = 0;
        mem.U32(actor + 0x2b0) = 0;
    }

    // Actual ZM006728a0: old script retirement precedes new script execution,
    // live DObj notetrack delivery and finally the VM clock increment.
    void Actor_SetAnimScript(uint actor, uint descriptor, byte moveMode, int animMode)
    {
        var script = Actor_AnimationDescriptor(descriptor);
        Actor_PreflightAnimationScript(actor);
        uint entity = mem.U32(actor + 4);
        if (entity == 0) throw Trap(0x006728a0, "Actor_SetAnimScript: missing entity");
        if (mem.U32(actor + 0x508) == descriptor)
        {
            int mode = mem.I32(actor + 0x52c);
            mem.I32(actor + 0x528) = mode != 0 ? mode : animMode;
            if (mem.U8(actor + 0x520) == moveMode) return;
            mem.U8(actor + 0x520) = moveMode;
            GscVm.Scr_NotifyNum(inst, mem.I32(entity + GE.s_number), 0, scr_const["movemode"], 0);
            return;
        }
        // ZM0068f8f0 clears the high byte after decrementing the VM clock.
        inst.gScrVarPub.time = unchecked(inst.gScrVarPub.time - 1) & 0x00ffffff;
        Actor_KillAnimScript(actor);
        GscVm.Scr_RunCurrentThreads(inst);
        // ZM00419f30: preserve the code orientation when clearing the script mode.
        uint source = mem.I32(actor + 0x1c4) != 0 ? actor + 0x1c4 : actor + 0x1b4;
        uint target = source == actor + 0x1c4 ? actor + 0x1b4 : actor + 0x1c4;
        mem.Bytes(source, 16).CopyTo(mem.Bytes(target, 16));
        mem.I32(actor + 0x1c4) = 0;
        mem.I32(actor + 0xacc) = 0;
        mem.U8(actor + 0x523) = 1;
        mem.I32(actor + 0x52c) = 0;
        mem.U32(entity + GE.flags) &= ~0x2000u;
        uint previous = mem.U32(actor + 0x50c);
        if (previous != 0 && mem.U8(actor + 0x522) == 0)
        {
            uint end = Actor_AnimationDescriptor(previous).EndFunction;
            if (end != 0) ExecEntThreadAndFree(mem.I32(entity + GE.s_number), end);
        }
        mem.U8(actor + 0x522) = 1;
        foreach (uint offset in new uint[] { 0x4e8, 0x4ec })
        {
            ushort text = mem.U16(actor + offset);
            if (text != 0) sl.SL_RemoveRefToString(text);
            mem.U16(actor + offset) = 0;
        }
        mem.U32(actor) |= 8;
        mem.U32(actor + 0x508) = descriptor;
        mem.I32(actor + 0x528) = animMode;
        mem.U8(actor + 0x520) = moveMode;
        mem.U16(actor + 0x341) = 0;
        mem.U32(actor + 0x2ac) = mem.U32(actor + 0x2b0) = 0;
        if (script.Function != 0)
            mem.U16(actor + 0x504) = GscVm.Scr_ExecEntThreadNum(inst, mem.I32(entity + GE.s_number), 0, script.Function, 0, 0);
        G_DObjUpdateActorServerTimeIfLive(entity);
        GscVm.Scr_IncTime(inst);
    }
}
