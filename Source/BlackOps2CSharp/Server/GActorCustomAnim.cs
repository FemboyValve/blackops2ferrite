using T6.Content.Gsc;

namespace T6.Game;

// The custom-animation state (AIS_CUSTOMANIM, 10): the animcustom script method (t6zm 00906f90) and the state's Think
// (00519f40 -> 00587ca0). The actor's own scr_animscript_t anim.AnimScriptSpecific (+510 func, +514 end func,
// +518 name) is the descriptor; its identity is the actor slot, its contents what animcustom stored last.
internal sealed partial class T6ServerGame
{
    readonly Dictionary<uint, uint> actorCustomAnimScripts = [];

    uint Actor_CustomAnimScript(uint actor)
    {
        var script = new ActorAnimationScript(mem.U32(actor + 0x510), mem.U32(actor + 0x514), mem.U16(actor + 0x518));
        if (actorCustomAnimScripts.TryGetValue(actor, out uint id))
            actorAnimationDescriptors[id] = script;
        else
        {
            id = Actor_RegisterAnimationScript(script);
            actorCustomAnimScripts[actor] = id;
        }
        return id;
    }

    void RegisterActorCustomAnimMethods()
    {
        Method(0x00908bb0, (g, e) => g.ActorCmd_AnimCustom(e));                                 // t6zm 00906f90
    }

    // ===== t6zm 00906f90: ActorCmd_AnimCustom(func[, endFunc]) =====
    void ActorCmd_AnimCustom(scr_entref_t entref)
    {
        uint actor = entref.classnum == 0 ? mem.U32(T6GameMemory.Ent(entref.entnum) + GL.gentity_t.actor) : 0;
        if (actor == 0)
        {
            GscVm.Scr_ObjectError(inst, "not an actor");
            return;
        }
        if (!Actor_PushState(actor, 10)) return;                                                // 00906fc9 004abd20
        uint function = GscVm.Scr_GetFunc(inst, 0);
        uint end = GscVm.Scr_GetNumParam(inst) > 1 ? GscVm.Scr_GetFunc(inst, 1) : 0;
        Actor_KillAnimScript(actor);                                                            // 00907002 00680c20
        mem.U32(actor + 0x510) = function;
        mem.U32(actor + 0x514) = end;
        sl.Scr_SetString(ref mem.U16(actor + 0x518), scr_const["_custom"]);                     // 00907022 005b68f0
        Actor_CustomAnimScript(actor);
    }

    // ===== t6zm 00587ca0: Actor_CustomAnim_Think (ECX) =====
    int Actor_CustomAnim_Think(uint actor)
    {
        if (mem.U8(actor + 0x2dc) == 0)                                                         // nodeSelect.keepNodeDuringScriptedAnim
        {
            mem.U16(actor + 0x341) = 0;                                                         // 006836e0
            mem.I32(actor + 0x2b0) = 0;
            mem.I32(actor + 0x2ac) = 0;
            Sentient_ClaimNode(mem.U32(actor + 8), 0);                                          // 00587cc0 0048a8e0
        }
        Actor_ClearPath(actor);                                                                 // 00587cc7 0054b450
        // 004869e0: the script's own anim mode when it set one (+52c), else AI_ANIM_USE_BOTH_DELTAS; goal weight on.
        int mode = mem.I32(actor + 0x52c);
        Actor_SetAnimScript(actor, Actor_CustomAnimScript(actor), 0, mode != 0 ? mode : 4);
        mem.U8(actor + 0x524) = 1;
        if (!Actor_IsAnimScriptAlive(actor))                                                    // 00587cdf 00654010
        {
            Actor_PopState(actor);                                                              // 00587cea 00682590
            return ActorThinkRepeat;
        }
        Actor_PreThink(actor);                                                                  // 00587cf6 006b6d10
        Actor_UpdateOriginAndAngles(actor);                                                     // 00587cfd 005ff9a0
        return ActorThinkDone;
    }
}
