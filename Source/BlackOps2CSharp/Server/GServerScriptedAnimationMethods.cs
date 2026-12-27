using System.Buffers.Binary;
using T6.Content.Gsc;
using static T6.Content.Gsc.VarType;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    void RegisterServerScriptedAnimationMethods()
    {
        // Canonical shared MP lookup identities, not paired ZM code addresses. The paired ZM wrappers 00858190
        // (animscripted) and 008581b0 (animscriptedskiprestart) both pass bDelayForActor 1 (their last pushed word,
        // which 005e08e0 never reads, is the only difference); startscriptedanim (00908510) passes 0.
        Method(0x008593f0, (game, self) => game.ScrCmd_ActorAnimscripted(self, true));
        Method(0x00859410, (game, self) => game.ScrCmd_ActorAnimscripted(self, true));
        Method(0x0090a140, (game, self) => game.ActorCmd_StartScriptedAnim(self));
        Method(0x004af580, (game, self) => game.ScrCmd_StopActorAnimscripted(self));
        Method(0x00859380, (game, self) => game.GScr_UseAnimTree(self));
        Method(0x00859360, (game, self) => game.GScr_SetAnim(self));
        Method(0x0085b340, (game, self) => game.GScr_ClearAnim(self));
        Method(0x00858fa0, (game, self) => game.GScr_GetMoverEnt(self));
    }

    // ===== t6zm 00908510: ActorCmd_StartScriptedAnim: an actor's animscripted without the delay (the scripted
    // state's own anim script, zm_scripted.gsc, plays it from inside the actor's think) =====
    void ActorCmd_StartScriptedAnim(scr_entref_t self)
    {
        if (self.classnum != 0 || mem.U32(T6GameMemory.Ent(self.entnum) + GL.gentity_t.actor) == 0)
            GscVm.Scr_ObjectError(inst, "not an actor");                                        // 00908535 004e62d0
        ScrCmd_ActorAnimscripted(self, false);                                                  // 0090854b 005e08e0
    }

    // ===== t6zm 005e08e0: ScrCmd_animscriptedInternal(entref, bDelayForActor) =====
    void ScrCmd_ActorAnimscripted(scr_entref_t self, bool delayed)
    {
        uint entity = EntityOfEntref(self);
        if (Com_GetServerDObj(mem.I32(entity + GE.s_number)) == null)
            GscVm.Scr_ObjectError(inst, "No model exists.");
        Span<float> origin = stackalloc float[3], angles = stackalloc float[3];
        GscVm.Scr_GetVector(inst, 0, origin); GscVm.Scr_GetVector(inst, 1, angles);
        ushort stateName = (ushort)GscVm.Scr_GetConstString(inst, 2);
        int type = mem.U16(entity + 0x6a) & 0xff;
        if (!zombieAiAnimDefs.TryGetValue(type, out var definition) || definition.States == null)
            throw Trap(0x005e08e0, "animscripted requires its authored AnimStateDef owner");
        int state = Array.FindIndex(definition.States, entry => entry.Name == stateName);
        if (state < 0)
            GscVm.Scr_Error(inst, $"ScrCmd_animscriptedInternal: state '{S(sl.SL_ConvertToString(stateName))}' not found in AnimStateDef '{S(sl.SL_ConvertToString(definition.Name))}'", false);
        int substate = -1; ushort alias = 0, mode = 0;
        uint parameters = GscVm.Scr_GetNumParam(inst);
        if (parameters > 3)
        {
            int valueType = GscVm.Scr_GetType(inst, 3);
            if (valueType == VAR_INTEGER) substate = GscVm.Scr_GetInt(inst, 3);
            else if (valueType == VAR_STRING) alias = (ushort)GscVm.Scr_GetConstString(inst, 3);
            else if (valueType != VAR_UNDEFINED)
                GscVm.Scr_ParamError(inst, 1, "ScrCmd_animscriptedInternal: substate must be either int, string, or unspecified (to select at random)");
            mode = parameters < 5 || GscVm.Scr_GetType(inst, 4) == VAR_UNDEFINED
                ? scr_const["normal"] : (ushort)GscVm.Scr_GetConstString(inst, 4);
            if (mode != scr_const["normal"] && mode != scr_const["deathplant"])
                GscVm.Scr_Error(inst, $"Illegal mode {S(sl.SL_ConvertToString(mode))} for animScripted. Valid modes are normal and deathplant", false);
        }
        var (actor, _, _) = G_PreflightScriptedActor(entity);
        if (mode == scr_const["deathplant"])
            throw Trap(0x005e08e0, "animscripted actor deathplant owner is not ported");
        if (!delayed)
        {
            // 005e0bdd..005e0d74: the substate (seeded by (number + level.time) * number), the entity animation state, the
            // animation, G_Animscripted, then the actor's immediate move and animation-state update.
            int number = mem.I32(entity + GE.s_number);
            uint seed = unchecked((uint)((number + level_time) * number));
            string asdName = S(sl.SL_ConvertToString(definition.Name));
            int sub = Asd_GetAnimSubStateIndex(entity, state, alias, substate, ref seed, 0x005e0c00);
            if (sub == -3)
                GscVm.Scr_Error(inst, $"ScrCmd_animscriptedInternal: stateIndex '{state}' out of range in AnimStateDef '{asdName}'", false);
            else if (sub == -4)
                GscVm.Scr_Error(inst, $"ScrCmd_animscriptedInternal: subStateAlias '{S(sl.SL_ConvertToString(alias))}' not found in state '{S(sl.SL_ConvertToString(stateName))}' in AnimStateDef '{asdName}'", false);
            else if (sub == -5)
                GscVm.Scr_Error(inst, $"ScrCmd_animscriptedInternal: subStateIndex '-5' not found in state '{S(sl.SL_ConvertToString(stateName))}' in AnimStateDef '{asdName}'", false);
            Asd_SetAnimState(entity, state, sub);                                               // 005e0cca 0069f040
            Asd_GetAnim(entity, state, sub, out ushort anim, 0x005e0cd7);                       // 005e0cd7 004b6d80
            float goalTime = DvarBool("tu11_use_animscripted_blends") ? 0.2f : 0f;              // 005e0ce2 bea744
            G_Animscripted(entity, origin, angles, anim, 0, 0, goalTime, 0f);                   // 005e0d2e 0057a650
            uint flags = mem.U32(entity + GE.flags);
            if ((flags & 0x2000) == 0) mem.U32(entity + GE.flags) = flags | 0x40000;
            Actor_UpdateOriginAndAngles(actor);                                                 // 005e0d54 005ff9a0
            BG_Actor_UpdateAnimationState(-1, entity);                                          // 005e0d74 00507260
            return;
        }
        if (g_scr_data.scripted_init == 0)
            throw Trap(0x005e08e0, "animscriptedskiprestart requires its loaded authored scripted_init function");
        Actor_PreflightAnimationScript(actor);
        // Preflight VM pushes before queuing state or killing the previous script.
        if (inst.gScrVmPub.top + 5 >= inst.vmValues.Length)
            throw Trap(0x005e08e0, "animscriptedskiprestart cannot admit its five VM arguments");
        Actor_PushScriptedState(actor);
        Actor_KillAnimScript(actor);
        if (mode == 0) GscVm.Scr_AddUndefined(inst); else GscVm.Scr_AddConstString(inst, mode);
        if (alias != 0) GscVm.Scr_AddConstString(inst, alias);
        else if (substate == -1) GscVm.Scr_AddUndefined(inst);
        else GscVm.Scr_AddInt(inst, substate);
        GscVm.Scr_AddConstString(inst, stateName);
        GscVm.Scr_AddVector(inst, angles);
        GscVm.Scr_AddVector(inst, origin);
        ushort thread = GscVm.Scr_ExecEntThreadNum(inst, mem.I32(entity + GE.s_number), 0, g_scr_data.scripted_init, 5, 0);
        GscVariable.RemoveRefToObject(inst, thread);
    }

    void ScrCmd_StopActorAnimscripted(scr_entref_t self)
    {
        uint entity = EntityOfEntref(self);
        uint actor = mem.U32(entity + GL.gentity_t.actor);
        if (actor == 0 || mem.I32(actor + 0xc) != 2 || mem.U32(actor + 4) != entity)
            throw Trap(0x004af580, "stopanimscripted selected living actor owner is not ported for this entity");
        var bytes = G_ScriptedAnimationBytes(entity);
        uint depth = mem.U32(actor + 0xd0);
        if (depth >= ActorStateStackCapacity)
            throw Trap(0x004af580, "stopanimscripted simulated stack exceeds the native owner");
        bool pop = mem.I32(actor + 0xb8 + depth * 4) == 9;
        if (pop && (depth == 0 || mem.U32(actor + 0xb4) >= ActorTransitionCapacity))
            throw Trap(0x004af580, "stopanimscripted cannot admit its real POP transition");
        // Native only converts the optional diagnostic blend while anim !=0.
        if (!bytes.IsEmpty && BinaryPrimitives.ReadUInt16LittleEndian(bytes[0x60..]) != 0 &&
            GscVm.Scr_GetNumParam(inst) != 0 && GscVm.Scr_GetType(inst, 0) != VAR_UNDEFINED)
            _ = GscVm.Scr_GetFloat(inst, 0);
        if (pop) Actor_PopState(actor);
        G_FreeScriptedAnimation(entity);
    }
}

